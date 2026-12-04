using System.Text.Json.Nodes;

namespace ShellyDesk;

internal sealed record FirmwareStage(string? Version, int? StepsRemaining, double? Uptime)
{
    public static FirmwareStage FromSystemStatus(JsonNode? system)
    {
        var stable = system.At("available_updates").At("stable");
        return new(stable.Str("version"), stable.Number("nsteps") is >= 0 and <= int.MaxValue and var steps ? (int)steps : null,
            system.Number("uptime"));
    }
}

internal enum FirmwarePhase { Updating, BetweenSteps, FinalStep, Confirmed }

internal sealed class FirmwareProgress(string target, bool multipleSteps, double? initialUptime)
{
    private bool restartObserved;
    private bool finalStep;
    public bool MultipleSteps { get; private set; } = multipleSteps;
    public FirmwarePhase Phase { get; private set; } = FirmwarePhase.Updating;

    public void LostContact() => restartObserved = true;

    public FirmwarePhase Observe(string installed, FirmwareStage? stage)
    {
        if (installed == target) return Phase = FirmwarePhase.Confirmed;
        if (stage?.Version == target && stage.StepsRemaining > 0) MultipleSteps = true;
        if (initialUptime is double original && stage?.Uptime is double uptime && uptime < original) restartObserved = true;
        if (MultipleSteps && stage?.Version == target && stage.StepsRemaining == 0) finalStep = true;
        return Phase = finalStep ? FirmwarePhase.FinalStep :
            MultipleSteps && restartObserved ? FirmwarePhase.BetweenSteps : FirmwarePhase.Updating;
    }
}
