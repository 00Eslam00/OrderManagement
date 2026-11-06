using System.Text.Json;
using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace BuildingBlocks.Web.Tests;

public sealed class GlobalExceptionHandlerTests
{
    private static async Task<(int Status, JsonElement Body)> Handle(Exception exception)
    {
        var services = new ServiceCollection().AddLogging().AddProblemDetails().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Response.Body = new MemoryStream();

        var handler = ActivatorUtilities.CreateInstance<GlobalExceptionHandler>(services);
        (await handler.TryHandleAsync(context, exception, TestContext.Current.CancellationToken)).ShouldBeTrue();

        context.Response.Body.Position = 0;
        var body = await JsonSerializer.DeserializeAsync<JsonElement>(context.Response.Body, cancellationToken: TestContext.Current.CancellationToken);
        return (context.Response.StatusCode, body);
    }

    [Fact]
    public async Task Concurrency_conflict_becomes_409()
    {
        var (status, body) = await Handle(new ConcurrencyConflictException("stale"));

        status.ShouldBe(StatusCodes.Status409Conflict);
        body.GetProperty("code").GetString().ShouldBe("Concurrency.Conflict");
    }

    [Fact]
    public async Task Unique_constraint_violation_becomes_409()
    {
        var (status, body) = await Handle(new UniqueConstraintViolationException("dup"));

        status.ShouldBe(StatusCodes.Status409Conflict);
        body.GetProperty("code").GetString().ShouldBe("Concurrency.Duplicate");
    }

    [Fact]
    public async Task Bad_request_from_model_binding_keeps_its_400_status()
    {
        var (status, body) = await Handle(new BadHttpRequestException("Malformed JSON", StatusCodes.Status400BadRequest));

        status.ShouldBe(StatusCodes.Status400BadRequest);
        body.GetProperty("code").GetString().ShouldBe("Request.Invalid");
    }

    [Fact]
    public async Task Unexpected_exception_becomes_500_without_leaking_details()
    {
        var (status, body) = await Handle(new InvalidOperationException("connection string has password=secret"));

        status.ShouldBe(StatusCodes.Status500InternalServerError);
        body.GetProperty("code").GetString().ShouldBe("Server.Error");
        body.GetRawText().ShouldNotContain("secret");
    }
}
