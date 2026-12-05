using PicHarbor.Server.Tasks;

namespace PicHarbor.Server.Endpoints;

public static class TaskEndpoints
{
    public static IEndpointRouteBuilder MapTaskEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/tasks/android-backup", (StartAndroidBackupRequest? request, ServerTaskManager manager) =>
        {
            if (request is null)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Request body is required.");
            }

            return ToHttpResult(manager.StartAndroidBackup(request));
        });

        endpoints.MapPost("/api/tasks/google-photos-sync", (StartGooglePhotosSyncRequest? request, ServerTaskManager manager) =>
        {
            if (request is null)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Request body is required.");
            }

            return ToHttpResult(manager.StartGooglePhotosSync(request));
        });

        endpoints.MapPost("/api/tasks/iphone-backup", (StartIPhoneBackupRequest? request, ServerTaskManager manager) =>
        {
            if (request is null)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Request body is required.");
            }

            return ToHttpResult(manager.StartIPhoneBackup(request));
        });

        endpoints.MapPost("/api/tasks/iphone-sync", (StartIPhoneSyncRequest? request, ServerTaskManager manager) =>
        {
            if (request is null)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Request body is required.");
            }

            return ToHttpResult(manager.StartIPhoneSync(request));
        });

        endpoints.MapPost("/api/tasks/android-sync", (StartAndroidSyncRequest? request, ServerTaskManager manager) =>
        {
            if (request is null)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Request body is required.");
            }

            return ToHttpResult(manager.StartAndroidSync(request));
        });

        endpoints.MapGet("/api/tasks", (ServerTaskManager manager) =>
            Results.Ok(new { tasks = manager.ListTasks() }));

        endpoints.MapGet("/api/tasks/{taskId}", (string taskId, ServerTaskManager manager) =>
        {
            ServerTaskStatus? task = manager.GetTask(taskId);
            return task is null
                ? ApiError.Result(StatusCodes.Status404NotFound, "TASK_NOT_FOUND", $"Task '{taskId}' not found.")
                : Results.Ok(task);
        });

        endpoints.MapGet("/api/tasks/{taskId}/items", (string taskId, string? status, ServerTaskManager manager) =>
        {
            TaskItemsSnapshot? snapshot = manager.GetTaskItems(taskId, status);
            return snapshot is null
                ? ApiError.Result(StatusCodes.Status404NotFound, "TASK_NOT_FOUND", $"Task '{taskId}' not found.")
                : Results.Ok(new
                {
                    taskId = snapshot.TaskId,
                    kind = snapshot.Kind,
                    state = snapshot.State,
                    counts = new
                    {
                        copied = snapshot.CopiedCount,
                        skipped = snapshot.SkippedCount,
                        failed = snapshot.FailedCount
                    },
                    items = snapshot.Items
                });
        });

        endpoints.MapPost("/api/tasks/{taskId}/pause", (string taskId, ServerTaskManager manager) =>
            ToHttpResult(manager.PauseTask(taskId)));

        endpoints.MapPost("/api/tasks/{taskId}/resume", (string taskId, ServerTaskManager manager) =>
            ToHttpResult(manager.ResumeTask(taskId)));

        endpoints.MapPost("/api/tasks/{taskId}/cancel", (string taskId, ServerTaskManager manager) =>
            ToHttpResult(manager.CancelTask(taskId)));

        endpoints.MapPost("/api/tasks/tools/library-check", (LibraryMaintenanceRequest? body, ServerTaskManager manager) =>
            ToHttpResult(manager.StartLibraryCheck(body?.LibraryId, body?.Deep ?? false)));

        endpoints.MapPost("/api/tasks/tools/exif-sync", (ExifSyncToolRequest? body, ServerTaskManager manager) =>
            ToHttpResult(manager.StartExifSync(
                body?.LibraryId,
                body?.SyncLastWriteTime ?? true,
                body?.SyncCreationTime ?? false)));

        endpoints.MapPost("/api/tasks/tools/db-repair", (LibraryMaintenanceRequest? body, ServerTaskManager manager) =>
            ToHttpResult(manager.StartDbRepair(body?.LibraryId)));

        return endpoints;
    }

    private static IResult ToHttpResult(TaskOperationResult result)
    {
        if (!result.Succeeded)
        {
            return ApiError.Result(result.StatusCode, result.ErrorCode ?? "TASK_ERROR", result.ErrorMessage ?? "Task operation failed.");
        }

        return Results.Json(result.Task, statusCode: result.StatusCode);
    }
}
