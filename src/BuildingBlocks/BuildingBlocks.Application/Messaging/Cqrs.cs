using BuildingBlocks.Domain;
using MediatR;

namespace BuildingBlocks.Application.Messaging;

/// <summary>Marker for every command, so pipeline behaviors can target writes only.</summary>
public interface IBaseCommand;

/// <summary>
/// Opt-in for commands that are safe to re-run from scratch when their save hits a concurrency conflict:
/// the handler reloads current state and re-applies the change. Don't use it for commands with side effects
/// outside the unit of work.
/// </summary>
public interface IRetryOnConcurrencyConflict;

/// <summary>A write that returns no value.</summary>
public interface ICommand : IRequest<Result>, IBaseCommand;

/// <summary>A write that returns a value (e.g. the new aggregate id).</summary>
public interface ICommand<TResponse> : IRequest<Result<TResponse>>, IBaseCommand;

/// <summary>A read. Never changes state; never commits a unit of work.</summary>
public interface IQuery<TResponse> : IRequest<Result<TResponse>>;

public interface ICommandHandler<in TCommand> : IRequestHandler<TCommand, Result>
    where TCommand : ICommand;

public interface ICommandHandler<in TCommand, TResponse> : IRequestHandler<TCommand, Result<TResponse>>
    where TCommand : ICommand<TResponse>;

public interface IQueryHandler<in TQuery, TResponse> : IRequestHandler<TQuery, Result<TResponse>>
    where TQuery : IQuery<TResponse>;
