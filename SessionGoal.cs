using System.Globalization;

namespace WalkingPad;

internal enum GoalKind { Steps, ActiveMinutes, DistanceMetres, Kilocalories }

internal sealed record SessionGoal(GoalKind Kind, int Target)
{
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    internal bool IsValid => Target > 0 && Enum.IsDefined(Kind) &&
        (Kind != GoalKind.ActiveMinutes || Target % 10 == 0);

    internal string Label => Kind switch
    {
        GoalKind.Steps => $"{Target.ToString("N0", French)} pas",
        GoalKind.DistanceMetres => $"{(Target / 1000m).ToString("0.###", French)} km",
        GoalKind.Kilocalories => $"{Target.ToString("N0", French)} kcal",
        _ => Target < 60 ? $"{Target} min" :
            Target % 60 == 0 ? $"{Target / 60} h" : $"{Target / 60} h {Target % 60:00}"
    };

    internal long? ActiveSecondsRemaining(TimeSpan activeTime) => Kind == GoalKind.ActiveMinutes && IsValid
        ? (long)Math.Ceiling(Math.Max(0, (TimeSpan.FromMinutes(Target) - activeTime).TotalSeconds))
        : null;

    internal bool Reached(int? steps, TimeSpan activeTime, int? metres = null, int? calories = null) =>
        IsValid && (Kind switch
        {
            GoalKind.Steps => steps >= Target,
            GoalKind.ActiveMinutes => activeTime >= TimeSpan.FromMinutes(Target),
            GoalKind.DistanceMetres => metres >= Target,
            GoalKind.Kilocalories => calories >= Target,
            _ => false
        });
}
