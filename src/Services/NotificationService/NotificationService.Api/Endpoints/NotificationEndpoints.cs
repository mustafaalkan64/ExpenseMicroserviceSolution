using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Common;
using BuildingBlocks.Application.Extensions;
using BuildingBlocks.Application.Security;
using MediatR;
using NotificationService.Application.Features.Notifications.ManageNotifications;
using NotificationService.Domain.Enums;

namespace NotificationService.Api.Endpoints;

public sealed class NotificationEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/notifications")
            .WithTags("Notifications")
            .RequireAuthorization(AuthorizationPolicies.AuthenticatedUser);

        group.MapGet("", async (
                bool? isRead,
                NotificationType? type,
                int? pageNumber,
                int? pageSize,
                ISender sender,
                HttpContext httpContext,
                CancellationToken ct) =>
            {
                var query = new GetNotificationsQuery(
                    isRead,
                    type,
                    pageNumber ?? PaginationDefaults.DefaultPageNumber,
                    pageSize ?? PaginationDefaults.DefaultPageSize);

                var result = await sender.Send(query, ct);
                return result.ToHttpResult(httpContext);
            })
            .WithName("GetNotifications")
            .Produces<PagedResult<NotificationResponse>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapPatch("/{id:guid}/read", async (
                Guid id,
                ISender sender,
                HttpContext httpContext,
                CancellationToken ct) =>
            {
                var result = await sender.Send(new MarkNotificationReadCommand(id), ct);
                return result.ToHttpResult(httpContext);
            })
            .WithName("MarkNotificationRead")
            .Produces<NotificationResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/{id:guid}", async (
                Guid id,
                ISender sender,
                HttpContext httpContext,
                CancellationToken ct) =>
            {
                var result = await sender.Send(new DeleteNotificationCommand(id), ct);
                return result.ToHttpResult(httpContext);
            })
            .WithName("DeleteNotification")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
