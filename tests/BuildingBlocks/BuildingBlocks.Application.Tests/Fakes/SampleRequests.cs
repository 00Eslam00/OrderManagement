using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Domain;
using FluentValidation;

namespace BuildingBlocks.Application.Tests.Fakes;

public sealed record CreateWidget(string Name, int Quantity) : ICommand<Guid>;

public sealed class CreateWidgetValidator : AbstractValidator<CreateWidget>
{
    public CreateWidgetValidator()
    {
        RuleFor(x => x.Name).NotEmpty();
        RuleFor(x => x.Quantity).GreaterThan(0);
    }
}

public sealed class CreateWidgetHandler(HandlerProbe probe) : ICommandHandler<CreateWidget, Guid>
{
    public Task<Result<Guid>> Handle(CreateWidget request, CancellationToken cancellationToken)
    {
        probe.Calls++;
        return Task.FromResult<Result<Guid>>(Guid.NewGuid());
    }
}

public sealed record DeleteWidget(Guid Id) : ICommand;

public sealed class DeleteWidgetHandler(HandlerProbe probe) : ICommandHandler<DeleteWidget>
{
    public static readonly Error NotFound = Error.NotFound("Widget.NotFound", "Widget not found.");

    public Task<Result> Handle(DeleteWidget request, CancellationToken cancellationToken)
    {
        probe.Calls++;
        return Task.FromResult<Result>(NotFound);
    }
}

public sealed record GetWidget(Guid Id) : IQuery<string>;

public sealed class GetWidgetHandler : IQueryHandler<GetWidget, string>
{
    public Task<Result<string>> Handle(GetWidget request, CancellationToken cancellationToken) =>
        Task.FromResult<Result<string>>("widget");
}

public sealed class HandlerProbe
{
    public int Calls { get; set; }
}
