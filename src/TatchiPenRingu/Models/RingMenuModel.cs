using System.Text.Json.Serialization;

namespace TatchiPenRingu.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RingActionKind
{
    XournalCommand,
    CustomShortcut,
    ToggleScrollZoomLock,
    OpenCompactKeyboard,
    OpenClipboardHistory,
    TextToolWithOptionalKeyboard
}

public sealed class RingAction
{
    public RingActionKind Kind { get; set; } = RingActionKind.XournalCommand;
    public string Command { get; set; } = "";
    public string Arg1 { get; set; } = "";
    public string Arg2 { get; set; } = "";
    public string Shortcut { get; set; } = "";
    public bool ForceCompactKeyboard { get; set; }

    public RingAction Clone() => new()
    {
        Kind = Kind,
        Command = Command,
        Arg1 = Arg1,
        Arg2 = Arg2,
        Shortcut = Shortcut,
        ForceCompactKeyboard = ForceCompactKeyboard
    };
}

public sealed class RingSubItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Label { get; set; } = "Sub Action";
    public string? IconKey { get; set; }
    public string? IconPath { get; set; }
    public string? BadgeText { get; set; }
    public string? SwatchHex { get; set; }
    public double SizeDotDiameter { get; set; }
    public string? AccentHex { get; set; }
    public RingAction Action { get; set; } = new();
    public string? ActiveMatchTool { get; set; }
    public int? ActiveMatchColor { get; set; }
    public string? ActiveMatchSize { get; set; }
    public string? ActiveMatchEraserType { get; set; }
    public string? ActiveMatchPageBg { get; set; }

    public string? ResolveIconPath()
    {
        if (!string.IsNullOrWhiteSpace(IconKey) && IconLibrary.TryGetPath(IconKey, out var path))
            return path;
        return IconPath;
    }

    public RingSubItem Clone() => new()
    {
        Id = Id,
        Label = Label,
        IconKey = IconKey,
        IconPath = IconPath,
        BadgeText = BadgeText,
        SwatchHex = SwatchHex,
        SizeDotDiameter = SizeDotDiameter,
        AccentHex = AccentHex,
        Action = Action.Clone(),
        ActiveMatchTool = ActiveMatchTool,
        ActiveMatchColor = ActiveMatchColor,
        ActiveMatchSize = ActiveMatchSize,
        ActiveMatchEraserType = ActiveMatchEraserType,
        ActiveMatchPageBg = ActiveMatchPageBg
    };
}

public sealed class RingMainItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Label { get; set; } = "Action";
    public string? SubLabel { get; set; }
    public string IconKey { get; set; } = "pen";
    public string? IconPath { get; set; }
    public string AccentHex { get; set; } = "#00C8A8";
    public RingAction DirectAction { get; set; } = new();
    public List<RingSubItem> SubItems { get; set; } = [];
    public string? ActiveMatchTool { get; set; }
    public bool IsScrollLockSlot { get; set; }

    public string ResolveIconPath()
    {
        if (!string.IsNullOrWhiteSpace(IconKey) && IconLibrary.TryGetPath(IconKey, out var path))
            return path;
        return !string.IsNullOrWhiteSpace(IconPath) ? IconPath : IconLibrary.GetPath("pen");
    }

    public RingMainItem Clone() => new()
    {
        Id = Id,
        Label = Label,
        SubLabel = SubLabel,
        IconKey = IconKey,
        IconPath = IconPath,
        AccentHex = AccentHex,
        DirectAction = DirectAction.Clone(),
        SubItems = SubItems.Select(s => s.Clone()).ToList(),
        ActiveMatchTool = ActiveMatchTool,
        IsScrollLockSlot = IsScrollLockSlot
    };
}

public static class RingGeometry
{
    public const double MainRingRadius = 122.0;
    public const double MainBubbleSize = 54.0;
    public const double CenterHubSize = 48.0;
    public const double SubBubbleSize = 42.0;
    public const double OuterRingExtent = MainRingRadius + (MainBubbleSize / 2.0) + 18.0;

    public readonly record struct Point2D(double X, double Y);

    public static Point2D ClampRingCenter(
        double desiredCenterX,
        double desiredCenterY,
        double workLeft,
        double workTop,
        double workWidth,
        double workHeight,
        double ringExtent = OuterRingExtent)
    {
        double margin = ringExtent + 10.0;
        double minX = workLeft + margin;
        double maxX = workLeft + workWidth - margin;
        double minY = workTop + margin;
        double maxY = workTop + workHeight - margin;

        double cx = minX <= maxX ? Math.Clamp(desiredCenterX, minX, maxX) : workLeft + workWidth / 2.0;
        double cy = minY <= maxY ? Math.Clamp(desiredCenterY, minY, maxY) : workTop + workHeight / 2.0;
        return new Point2D(cx, cy);
    }

    public static Point2D GetMainSlotCenter(double centerX, double centerY, int index, int totalCount, double radius = MainRingRadius)
    {
        if (totalCount <= 0) return new Point2D(centerX, centerY);
        double angleRad = (-Math.PI / 2.0) + (2.0 * Math.PI * index / totalCount);
        return new Point2D(
            centerX + radius * Math.Cos(angleRad),
            centerY + radius * Math.Sin(angleRad));
    }

    public static List<Point2D> GetSubRingCenters(
        double ringCenterX,
        double ringCenterY,
        double parentX,
        double parentY,
        int subCount,
        double workLeft,
        double workTop,
        double workWidth,
        double workHeight,
        double scale = 1.0)
    {
        var result = new List<Point2D>(subCount);
        if (subCount <= 0) return result;

        double baseAngle = Math.Atan2(parentY - ringCenterY, parentX - ringCenterX);

        int row1Count = subCount <= 4 ? subCount : Math.Min(4, (int)Math.Floor(subCount / 2.0));
        int row2Count = subCount - row1Count;

        var rawPoints = new List<Point2D>(subCount);
        double row1Step = row1Count <= 1 ? 0 : Math.Min(35.0, 110.0 / (row1Count - 1));
        AddArcRow(rawPoints, parentX, parentY, baseAngle, row1Count, radius: 74.0 * scale, stepDeg: row1Step);
        if (row2Count > 0)
        {
            double row2Step = row2Count <= 1 ? 0 : Math.Min(23.5, 144.0 / (row2Count - 1));
            AddArcRow(rawPoints, parentX, parentY, baseAngle, row2Count, radius: 122.0 * scale, stepDeg: row2Step);
        }

        double half = (SubBubbleSize * scale) / 2.0 + 10.0;
        double minX = rawPoints.Min(p => p.X) - half;
        double maxX = rawPoints.Max(p => p.X) + half;
        double minY = rawPoints.Min(p => p.Y) - half;
        double maxY = rawPoints.Max(p => p.Y) + half;

        double shiftX = 0, shiftY = 0;
        if (minX < workLeft) shiftX = workLeft - minX;
        else if (maxX > workLeft + workWidth) shiftX = (workLeft + workWidth) - maxX;

        if (minY < workTop) shiftY = workTop - minY;
        else if (maxY > workTop + workHeight) shiftY = (workTop + workHeight) - maxY;

        foreach (var p in rawPoints)
        {
            double fx = Math.Clamp(p.X + shiftX, workLeft + half, workLeft + workWidth - half);
            double fy = Math.Clamp(p.Y + shiftY, workTop + half, workTop + workHeight - half);
            result.Add(new Point2D(fx, fy));
        }

        return result;
    }

    private static void AddArcRow(List<Point2D> target, double originX, double originY, double centerAngleRad, int count, double radius, double stepDeg)
    {
        if (count <= 0) return;
        double stepRad = stepDeg * Math.PI / 180.0;
        double totalSpan = (count - 1) * stepRad;
        double startRad = centerAngleRad - totalSpan / 2.0;

        for (int i = 0; i < count; i++)
        {
            double a = startRad + i * stepRad;
            target.Add(new Point2D(
                originX + radius * Math.Cos(a),
                originY + radius * Math.Sin(a)));
        }
    }
}
