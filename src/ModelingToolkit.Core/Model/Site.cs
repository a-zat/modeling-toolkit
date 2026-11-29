namespace ModelingToolkit.Core.Model;

/// <summary>
/// Where a model is and when it is seen, for the sun and the sky of a rendering: kept with the model, so that each model
/// has its own north and place.
/// </summary>
public sealed record Site
{
    /// <summary>Where the model is, in degrees north, from -90 to 90.</summary>
    public double Latitude { get; init; } = 45.5;

    /// <summary>The direction of north from the Y axis of the model, in degrees counterclockwise.</summary>
    public double NorthAngle { get; init; }

    /// <summary>The hour of the day the rendering shows, from 0 to 24.</summary>
    public double TimeOfDay { get; init; } = 12;

    /// <summary>The day of the sun; null for the day the model is looked at.</summary>
    public DateOnly? Date { get; init; }

    /// <summary>The cover of clouds, from 0, a clear sky, to 1.</summary>
    public double Cloudiness { get; init; } = 0.35;

    /// <summary>The colour of the ground, as it is chosen and shown (sRGB, not linear); its alpha is not used.</summary>
    public Color GroundColor { get; init; } = new(0x5C / 255f, 0x6B / 255f, 0x4D / 255f);

    /// <summary>The site of a model that has none of its own, as one made or read from a file that does not say.</summary>
    public static Site Default { get; } = new();

    /// <summary>The site with each value within its range.</summary>
    public Site Normalized() => this with
    {
        Latitude = Math.Clamp(Latitude, -90, 90),
        TimeOfDay = Math.Clamp(TimeOfDay, 0, 24),
        Cloudiness = Math.Clamp(Cloudiness, 0, 1),
        NorthAngle = double.IsFinite(NorthAngle) ? NorthAngle : 0,
    };
}
