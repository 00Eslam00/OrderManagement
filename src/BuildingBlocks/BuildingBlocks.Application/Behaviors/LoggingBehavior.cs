using BuildingBlocks.Domain;
using MediatR;
using Microsoft.Extensions.Logging;

namespace BuildingBlocks.Application.Behaviors;

public sealed partial class LoggingBehavior<TRequest, TResponse>(ILogger<LoggingBehavior<TRequest, TResponse>> logger)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
    where TResponse : Result
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);
        var requestName = typeof(TRequest).Name;
        LogHandling(logger, requestName);

        try
        {
            var response = await next(cancellationToken).ConfigureAwait(false);

            if (response.IsFailure)
            {
                LogFailed(logger, requestName, response.Error.Code, response.Error.Description);
            }
            else
            {
                LogHandled(logger, requestName);
            }

            return response;
        }
        catch (Exception ex)
        {
            LogException(logger, ex, requestName);
            throw;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Handling {RequestName}")]
    private static partial void LogHandling(ILogger logger, string requestName);

    [LoggerMessage(Level = LogLevel.Information, Message = "Handled {RequestName}")]
    private static partial void LogHandled(ILogger logger, string requestName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{RequestName} failed with {ErrorCode}: {ErrorDescription}")]
    private static partial void LogFailed(ILogger logger, string requestName, string errorCode, string errorDescription);

    [LoggerMessage(Level = LogLevel.Error, Message = "{RequestName} threw an unhandled exception")]
    private static partial void LogException(ILogger logger, Exception exception, string requestName);
}
