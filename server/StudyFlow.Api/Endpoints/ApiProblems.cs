using Microsoft.AspNetCore.Http.HttpResults;
using StudyFlow.Api.Contracts;
using StudyFlow.Api.Validation;

namespace StudyFlow.Api.Endpoints;

/// <summary>Respuestas de error ProblemDetails con la extensión <c>code</c>.</summary>
internal static class ApiProblems
{
    public static ValidationProblem Validation(ValidationErrors errors) =>
        Validation(errors.ToDictionary());

    public static ValidationProblem Validation(IDictionary<string, string[]> errors) =>
        TypedResults.ValidationProblem(
            errors,
            title: "La petición no es válida.",
            extensions: Code(ErrorCodes.ValidationFailed));

    public static ProblemHttpResult Problem(int statusCode, string code, string title) =>
        TypedResults.Problem(statusCode: statusCode, title: title, extensions: Code(code));

    public static ProblemHttpResult Unauthorized(string code, string title) =>
        Problem(StatusCodes.Status401Unauthorized, code, title);

    /// <summary>400 <c>invalid_code</c> de los códigos de correo (erróneo, caducado, agotado o email sin cuenta).</summary>
    public static ProblemHttpResult InvalidEmailCode() =>
        Problem(StatusCodes.Status400BadRequest, ErrorCodes.InvalidCode,
            "El código no es correcto o ha caducado. Pide uno nuevo.");

    private static Dictionary<string, object?> Code(string code) => new(StringComparer.Ordinal) { ["code"] = code };
}
