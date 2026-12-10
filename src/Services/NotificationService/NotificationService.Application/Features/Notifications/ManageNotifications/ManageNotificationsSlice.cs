using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Common;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Domain.Abstractions;
using BuildingBlocks.Domain.Exceptions;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NotificationService.Domain.Entities;
using NotificationService.Domain.Enums;
using NotificationService.Domain.Repositories;

namespace NotificationService.Application.Features.Notifications.ManageNotifications;

public sealed record NotificationResponse(
    Guid Id,
    Guid TenantId,
    Guid ExpenseId,
    Guid? RecipientUserId,
    string? RecipientRole,
    string? RecipientEmail,
    string Type,
    string Channel,
    string Status,
    string Title,
    string Message,
    bool IsRead,
    DateTime? ReadAt,
    DateTime? SentAt,
    DateTime CreatedAt)
{
    public static NotificationResponse FromEntity(Notification n) => new(
        n.Id,
        n.TenantId,
        n.ExpenseId,
        n.RecipientUserId,
        n.RecipientRole,
        n.RecipientEmail,
        n.Type.ToString(),
        n.Channel.ToString(),
        n.Status.ToString(),
        n.Title,
        n.Message,
        n.IsRead,
        n.ReadAt,
        n.SentAt,
        n.CreatedAt);
}

// 1. Get Notifications Query
public sealed record GetNotificationsQuery(
    bool? IsRead = null,
    NotificationType? Type = null,
    int PageNumber = PaginationDefaults.DefaultPageNumber,
    int PageSize = PaginationDefaults.DefaultPageSize) : IRequest<PagedResult<NotificationResponse>>;

public sealed class GetNotificationsQueryValidator : AbstractValidator<GetNotificationsQuery>
{
    public GetNotificationsQueryValidator()
    {
        RuleFor(x => x.PageNumber).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, PaginationDefaults.MaxPageSize);
    }
}

public sealed class GetNotificationsQueryHandler(
    ICurrentUserService currentUserService,
    INotificationRepository notificationRepository)
    : IRequestHandler<GetNotificationsQuery, PagedResult<NotificationResponse>>
{
    public async Task<PagedResult<NotificationResponse>> Handle(
        GetNotificationsQuery request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.UserId ?? throw new UnauthorizedException();
        var isAdmin = currentUserService.IsInRole(StaticRoles.Admin);

        var filter = new NotificationQueryFilter(
            UserId: userId,
            Roles: currentUserService.Roles,
            IsAdmin: isAdmin,
            IsRead: request.IsRead,
            Type: request.Type,
            PageNumber: request.PageNumber,
            PageSize: request.PageSize);

        var (items, totalCount) = await notificationRepository.GetPagedAsync(filter, cancellationToken);
        var mapped = items.Select(NotificationResponse.FromEntity).ToList();

        return new PagedResult<NotificationResponse>(mapped, request.PageNumber, request.PageSize, totalCount);
    }
}

// 2. Mark Notification as Read Command
public sealed record MarkNotificationReadCommand(Guid NotificationId) : IRequest<NotificationResponse>;

public sealed class MarkNotificationReadCommandHandler(
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider,
    INotificationRepository notificationRepository,
    IUnitOfWork unitOfWork)
    : IRequestHandler<MarkNotificationReadCommand, NotificationResponse>
{
    public async Task<NotificationResponse> Handle(
        MarkNotificationReadCommand request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.UserId ?? throw new UnauthorizedException();
        var notification = await notificationRepository.GetByIdAsync(request.NotificationId, cancellationToken)
                           ?? throw new NotFoundException("Notification", request.NotificationId);

        notification.MarkAsRead(userId, currentUserService.Roles, dateTimeProvider.UtcNow);
        notificationRepository.Update(notification);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return NotificationResponse.FromEntity(notification);
    }
}

// 3. Soft Delete Notification Command
public sealed record DeleteNotificationCommand(Guid NotificationId) : IRequest<Unit>;

public sealed class DeleteNotificationCommandHandler(
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider,
    INotificationRepository notificationRepository,
    IUnitOfWork unitOfWork)
    : IRequestHandler<DeleteNotificationCommand, Unit>
{
    public async Task<Unit> Handle(DeleteNotificationCommand request, CancellationToken cancellationToken)
    {
        var userId = currentUserService.UserId ?? throw new UnauthorizedException();
        var notification = await notificationRepository.GetByIdAsync(request.NotificationId, cancellationToken)
                           ?? throw new NotFoundException("Notification", request.NotificationId);

        notification.EnsureCanAccess(userId, currentUserService.Roles);
        notificationRepository.SoftDelete(notification, userId, dateTimeProvider.UtcNow);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return Unit.Value;
    }
}

public sealed class NotificationEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/notifications", async (
                bool? isRead,
                NotificationType? type,
                int? pageNumber,
                int? pageSize,
                ISender sender,
                CancellationToken ct) =>
            {
                var query = new GetNotificationsQuery(
                    isRead,
                    type,
                    pageNumber ?? PaginationDefaults.DefaultPageNumber,
                    pageSize ?? PaginationDefaults.DefaultPageSize);

                var result = await sender.Send(query, ct);
                return Results.Ok(result);
            })
            .WithTags("Notifications")
            .WithName("GetNotifications")
            .RequireAuthorization(AuthorizationPolicies.AuthenticatedUser)
            .Produces<PagedResult<NotificationResponse>>(StatusCodes.Status200OK);

        app.MapPatch("/api/notifications/{id:guid}/read", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                var result = await sender.Send(new MarkNotificationReadCommand(id), ct);
                return Results.Ok(result);
            })
            .WithTags("Notifications")
            .WithName("MarkNotificationRead")
            .RequireAuthorization(AuthorizationPolicies.AuthenticatedUser)
            .Produces<NotificationResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapDelete("/api/notifications/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new DeleteNotificationCommand(id), ct);
                return Results.NoContent();
            })
            .WithTags("Notifications")
            .WithName("DeleteNotification")
            .RequireAuthorization(AuthorizationPolicies.AuthenticatedUser)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
