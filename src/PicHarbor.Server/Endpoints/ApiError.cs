namespace PicHarbor.Server.Endpoints;

public sealed record ApiErrorBody(string Code, string Message);

public sealed record ApiErrorEnvelope(ApiErrorBody Error);

public static class ApiError
{
    public static ApiErrorEnvelope Payload(string code, string message) =>
        new(new ApiErrorBody(code, message));

    public static IResult Result(int statusCode, string code, string message) =>
        Results.Json(Payload(code, message), statusCode: statusCode);
}
