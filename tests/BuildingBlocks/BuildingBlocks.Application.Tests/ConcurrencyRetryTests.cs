using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Behaviors;
using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Application.Tests.Fakes;
using BuildingBlocks.Domain;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace BuildingBlocks.Application.Tests;

public sealed record AdjustWidget(int Delta) : ICommand, IRetryOnConcurrencyConflict;

public sealed class AdjustWidgetHandler(HandlerProbe probe) : ICommandHandler<AdjustWidget>
{
    public Task<Result> Handle(AdjustWidget request, CancellationToken cancellationToken)
    {
        probe.Calls++;
        return Task.FromResult(Result.Success());
    }
}

/// <summary>
/// A command marked <see cref="IRetryOnConcurrencyConflict"/> is re-run from scratch (handler + save) when the
/// save hits a stale write, after discarding the stale tracked state.
/// </summary>
public sealed class ConcurrencyRetryTests : IAsyncLifetime
{
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly HandlerProbe _probe = new();
    private ServiceProvider _provider = null!;

    private ISender Sender => _provider.GetRequiredService<ISender>();

    public ValueTask InitializeAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(_unitOfWork);
        services.AddSingleton(_probe);
        services.AddSingleton(new ConcurrencyRetryOptions { MaxAttempts = 3, BaseDelay = TimeSpan.Zero });
        services.AddCqrs(typeof(ConcurrencyRetryTests).Assembly);
        _provider = services.BuildServiceProvider();
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => _provider.DisposeAsync();

    private static ConcurrencyConflictException Conflict() => new("stale", new InvalidOperationException());

    [Fact]
    public async Task Retries_a_conflicting_command_with_fresh_state_until_it_succeeds()
    {
        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>())
            .Returns(_ => throw Conflict(), _ => throw Conflict(), _ => Task.FromResult(1));

        var result = await Sender.Send(new AdjustWidget(1), TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue();
        _probe.Calls.ShouldBe(3);
        _unitOfWork.Received(2).DiscardChanges();
    }

    [Fact]
    public async Task Gives_up_after_max_attempts_and_rethrows()
    {
        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).ThrowsAsync(Conflict());

        await Should.ThrowAsync<ConcurrencyConflictException>(
            () => Sender.Send(new AdjustWidget(1), TestContext.Current.CancellationToken));

        _probe.Calls.ShouldBe(3);
    }

    [Fact]
    public async Task Commands_not_marked_as_retryable_are_not_retried()
    {
        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).ThrowsAsync(Conflict());

        await Should.ThrowAsync<ConcurrencyConflictException>(
            () => Sender.Send(new CreateWidget("bolt", 1), TestContext.Current.CancellationToken));

        _probe.Calls.ShouldBe(1);
        _unitOfWork.DidNotReceive().DiscardChanges();
    }

    [Fact]
    public async Task Other_exceptions_are_not_retried()
    {
        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new TimeoutException());

        await Should.ThrowAsync<TimeoutException>(
            () => Sender.Send(new AdjustWidget(1), TestContext.Current.CancellationToken));

        _probe.Calls.ShouldBe(1);
    }
}
