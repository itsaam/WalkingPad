using System.Globalization;

namespace WalkingPad;

internal enum SpeedUnit { KilometresPerHour, MilesPerHour }

internal static class SpeedUnits
{
    private const decimal KilometresPerMile = 1.609344m;
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    internal static string Label(SpeedUnit unit) => unit == SpeedUnit.MilesPerHour ? "mph" : "km/h";
    internal static string PaceUnit(SpeedUnit unit) => unit == SpeedUnit.MilesPerHour ? "/mi" : "/km";

    internal static decimal DisplayValue(int centiKmh, SpeedUnit unit) => unit == SpeedUnit.MilesPerHour
        ? Math.Round(centiKmh / (100m * KilometresPerMile), 2)
        : centiKmh / 100m;

    internal static string Format(int? centiKmh, SpeedUnit unit)
    {
        if (centiKmh is not int speed) return "–";
        string format = unit == SpeedUnit.MilesPerHour || speed % 10 != 0 ? "0.00" : "0.0";
        return DisplayValue(speed, unit).ToString(format, French);
    }

    internal static decimal ToCentiKmh(decimal displayed, SpeedUnit unit) =>
        displayed * 100m * (unit == SpeedUnit.MilesPerHour ? KilometresPerMile : 1m);

    internal static int PaceSeconds(int centiKmh, SpeedUnit unit) => centiKmh > 0
        ? (int)Math.Round(360000m / centiKmh * (unit == SpeedUnit.MilesPerHour ? KilometresPerMile : 1m)) : 0;

    internal static bool TryTarget(decimal displayed, SpeedRange range, SpeedUnit unit, out int speed)
    {
        speed = 0;
        if (displayed < DisplayValue(range.Min, unit) || displayed > DisplayValue(range.Max, unit)) return false;
        decimal centiKmh = ToCentiKmh(displayed, unit);
        if (unit == SpeedUnit.KilometresPerHour &&
            (centiKmh != decimal.Truncate(centiKmh) || !range.Accepts((int)centiKmh))) return false;
        // An mph input can fall between two steps supported by the treadmill.
        speed = range.Fit((int)Math.Round(centiKmh));
        return true;
    }
}
