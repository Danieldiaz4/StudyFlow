using StudyFlow.Api.Contracts;
using StudyFlow.Api.Options;
using StudyFlow.Api.Services;

namespace StudyFlow.Api.Validation;

/// <summary>Validación de la entrada de salas (400 <c>validation_failed</c>).</summary>
public static class RoomValidator
{
    /// <summary>
    /// Plan: <c>studyMinutes</c>, <c>breakMinutes</c> y <c>blocks</c> obligatorios y dentro de sus rangos (5–90, 1–30 y
    /// 1–8 por defecto), con una duración total <c>blocks·study + (blocks−1)·break</c> de como mucho
    /// <c>MaxPlanMinutes</c> (240).
    /// </summary>
    public static RoomPlan? ValidatePlan(CreateRoomRequest request, RoomsOptions options, ValidationErrors errors)
    {
        var study = Range(request.StudyMinutes, options.MinStudyMinutes, options.MaxStudyMinutes, "studyMinutes",
            "El tiempo de estudio", errors);
        var rest = Range(request.BreakMinutes, options.MinBreakMinutes, options.MaxBreakMinutes, "breakMinutes",
            "El descanso", errors);
        var blocks = request.Blocks is { } b && b >= options.MinBlocks && b <= options.MaxBlocks ? b : (int?)null;
        if (blocks is null)
        {
            errors.Add("blocks", $"Los bloques deben estar entre {options.MinBlocks} y {options.MaxBlocks}.");
        }

        if (study is null || rest is null || blocks is null)
        {
            return null;
        }

        var plan = new RoomPlan(study.Value, rest.Value, blocks.Value);
        if (plan.TotalMinutes > options.MaxPlanMinutes)
        {
            errors.Add("plan", $"El plan no puede durar más de {options.MaxPlanMinutes} minutos.");
            return null;
        }

        return plan;
    }

    private static int? Range(int? raw, int min, int max, string field, string label, ValidationErrors errors)
    {
        if (raw is not { } value || value < min || value > max)
        {
            errors.Add(field, $"{label} debe estar entre {min} y {max} minutos.");
            return null;
        }

        return value;
    }
}
