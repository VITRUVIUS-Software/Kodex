using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Kodex.Platform;

/// <summary>
/// An expected refusal as a value (GUIDELINES.md, backend rule 6). The error is a stable
/// code that the client translates; exceptions stay for the unexpected.
/// </summary>
public readonly record struct Result(string? Error)
{
    public static Result Ok => default;

    public bool Failed => Error is not null;

    public static Result Fail(string error) => new(error);

    public ProblemHttpResult ToProblem(int statusCode = StatusCodes.Status400BadRequest) =>
        TypedResults.Problem(detail: Error, statusCode: statusCode);
}
