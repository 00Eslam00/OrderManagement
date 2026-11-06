using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Tests.Fakes;
using BuildingBlocks.Domain;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using NSubstitute;

namespace BuildingBlocks.Application.Tests;

/// <summary>Acceptance tests for the whole pipeline wired through DI: Logging → Validation → UnitOfWork → Handler.</summary>
public sealed class CqrsPipelineTests : IAsyncLifetime
{
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly HandlerProbe _probe = new();
    private readonly FakeLogCollector _logs = new();
    private ServiceProvider _provider = null!;

    private ISender Sender => _provider.GetRequiredService<ISender>();

    public ValueTask InitializeAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(new FakeLoggerProvider(_logs)));
        services.AddSingleton(_unitOfWork);
        services.AddSingleton(_probe);
        services.AddCqrs(typeof(CqrsPipelineTests).Assembly);
        _provider = services.BuildServiceProvider();
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => _provider.DisposeAsync();

    [Fact]
    public async Task Valid_command_reaches_handler_and_commits_unit_of_work()
    {
        var result = await Sender.Send(new CreateWidget("bolt", 3), TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldNotBe(Guid.Empty);
        _probe.Calls.ShouldBe(1);
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Invalid_command_returns_validation_error_without_calling_handler()
    {
        var result = await Sender.Send(new CreateWidget("", 0), TestContext.Current.CancellationToken);

        result.IsFailure.ShouldBeTrue();
        var error = result.Error.ShouldBeOfType<ValidationError>();
        error.Type.ShouldBe(ErrorType.Validation);
        error.Errors.Select(e => e.Code).ShouldBe(["Name", "Quantity"], ignoreOrder: true);
        _probe.Calls.ShouldBe(0);
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Failed_command_discards_its_changes_instead_of_committing()
    {
        var result = await Sender.Send(new DeleteWidget(Guid.NewGuid()), TestContext.Current.CancellationToken);

        result.Error.ShouldBe(DeleteWidgetHandler.NotFound);
        _probe.Calls.ShouldBe(1);
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());

        // A later save in the same scope (e.g. a message consumer recording its inbox entry) must not
        // persist half-applied changes from the failed command.
        _unitOfWork.Received(1).DiscardChanges();
    }

    [Fact]
    public async Task Query_never_commits_unit_of_work()
    {
        var result = await Sender.Send(new GetWidget(Guid.NewGuid()), TestContext.Current.CancellationToken);

        result.Value.ShouldBe("widget");
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Failures_are_logged_as_warnings_with_the_error_code()
    {
        await Sender.Send(new DeleteWidget(Guid.NewGuid()), TestContext.Current.CancellationToken);

        _logs.GetSnapshot().ShouldContain(r =>
            r.Level == LogLevel.Warning && r.Message.Contains("Widget.NotFound", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Unhandled_exceptions_are_logged_and_rethrown()
    {
        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>())
            .Returns<Task<int>>(_ => throw new InvalidOperationException("db down"));

        await Should.ThrowAsync<InvalidOperationException>(
            () => Sender.Send(new CreateWidget("bolt", 1), TestContext.Current.CancellationToken));

        _logs.GetSnapshot().ShouldContain(r => r.Level == LogLevel.Error && r.Exception is InvalidOperationException);
    }
}
