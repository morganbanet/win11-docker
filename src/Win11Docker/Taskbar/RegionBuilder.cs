namespace Win11Docker.Taskbar;

/// <summary>Look of the pills. All values are in logical (96 DPI) pixels.</summary>
public sealed record ShapeSettings
{
    public int CornerRadius { get; init; } = 16;
    public int MarginTop { get; init; } = 3;
    public int MarginBottom { get; init; } = 3;
    /// <summary>Extra room left and right of the measured icons.</summary>
    public int PaddingX { get; init; } = 6;
    /// <summary>Minimum distance between a pill and the left/right end of the taskbar.</summary>
    public int EdgeMargin { get; init; } = 3;
    /// <summary>False joins everything into a single pill spanning from the first to the last segment.</summary>
    public bool SeparateTray { get; init; } = true;
    /// <summary>Pills closer together than this are merged into one.</summary>
    public int MinGap { get; init; } = 12;
}

/// <summary>Pure geometry: measured segments + settings + DPI scale -> pills.</summary>
public static class RegionBuilder
{
    public static List<Pill> Build(int width, int height, IReadOnlyList<Segment> segments,
                                   ShapeSettings s, double scale)
    {
        var result = new List<Pill>();
        if (width <= 0 || height <= 0 || segments.Count == 0) return result;

        int Px(int logical) => (int)Math.Round(logical * scale, MidpointRounding.AwayFromZero);

        int top = Math.Clamp(Px(s.MarginTop), 0, height);
        int bottom = height - Math.Clamp(Px(s.MarginBottom), 0, height);
        if (bottom - top < 4)
        {
            // Margins ate the whole bar; ignore them rather than produce nothing.
            top = 0;
            bottom = height;
        }

        int minX = Math.Clamp(Px(s.EdgeMargin), 0, width / 4);
        int maxX = width - minX;
        int pad = Math.Max(0, Px(s.PaddingX));

        var spans = new List<(SegmentKind Kind, int Left, int Right)>();
        foreach (var seg in segments.OrderBy(x => x.Left))
        {
            int l = Math.Clamp(seg.Left - pad, minX, maxX);
            int r = Math.Clamp(seg.Right + pad, minX, maxX);
            if (r - l <= 0) continue;
            spans.Add((seg.Kind, l, r));
        }
        if (spans.Count == 0) return result;

        if (!s.SeparateTray && spans.Count > 1)
        {
            int l = spans.Min(x => x.Left), r = spans.Max(x => x.Right);
            spans.Clear();
            spans.Add((SegmentKind.Apps, l, r));
        }

        // Merge pills that touch or nearly touch (taskbar almost full).
        int minGap = Math.Max(0, Px(s.MinGap));
        var merged = new List<(SegmentKind Kind, int Left, int Right)>();
        foreach (var span in spans)
        {
            if (merged.Count > 0 && span.Left - merged[^1].Right < minGap)
            {
                var prev = merged[^1];
                var kind = prev.Kind == SegmentKind.Apps || span.Kind == SegmentKind.Apps
                    ? SegmentKind.Apps
                    : prev.Kind;
                merged[^1] = (kind, prev.Left, Math.Max(prev.Right, span.Right));
            }
            else
            {
                merged.Add(span);
            }
        }

        foreach (var (kind, l, r) in merged)
        {
            int radius = Math.Min(Math.Max(0, Px(s.CornerRadius)), Math.Min((bottom - top) / 2, (r - l) / 2));
            result.Add(new Pill(kind, new RectI(l, top, r, bottom), radius));
        }
        return result;
    }

    /// <summary>The whole taskbar as one square-cornered piece (used for "fill when maximised").</summary>
    public static List<Pill> FullBar(int width, int height) =>
        new() { new Pill(SegmentKind.Apps, new RectI(0, 0, width, height), 0) };
}
