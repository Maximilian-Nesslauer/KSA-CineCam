using Brutal.ImGuiApi;
using Brutal.Numerics;
using CineCam.Core;
using CineCam.Director.Countdown;
using KSA;

namespace CineCam.Features.Countdown;

// The styles without the stock bezel. The digits are in the gauge font of the game, as in the console style, and
// the small texts (a muted "T-", the status line with a coloured dot, the reason of an abort) in its monospaced font
// (FontManager.Fonts "JetBrainsMono-Regular"), whose zero has a dot and so does not suit large digits. Webcast lays
// a soft dark band along the edge of the picture instead of a box, Minimal keeps only a soft shadow under the text,
// Glass puts the text on a small translucent panel with a thin border.
internal static partial class CountdownOverlay
{
    private const string MonoFont = "JetBrainsMono-Regular";

    // Colours as ImGui packs them, 0xAABBGGRR.
    private const uint White = 0xFFFFFFFFu;
    private const uint Muted = 0xFFDCD4CCu;
    private const uint Shadow = 0xFF000000u;

    // Prefix false draws the whole clock, "T-00:08", in the digits. The status line has the size of the note.
    private readonly record struct Look(float Digits, bool Prefix, float Note, float Bold, float Shadow, float Line, bool Band, bool Panel);

    private static Look LookOf(CountdownStyle style) => style switch
    {
        CountdownStyle.Minimal => new Look(Digits: 62f, Prefix: false, Note: 23f, Bold: 0.02f, Shadow: 0.75f, Line: 0f, Band: false, Panel: false),
        CountdownStyle.Glass => new Look(Digits: 56f, Prefix: true, Note: 22f, Bold: 0f, Shadow: 0f, Line: 3f, Band: false, Panel: true),
        _ => new Look(Digits: 70f, Prefix: true, Note: 24f, Bold: 0.03f, Shadow: 0.5f, Line: 2f, Band: true, Panel: false),
    };

    // The share of the size of the monospaced font that its capitals fill.
    private const float MonoCapShare = 0.73f;

    // How far below the top of a line of text the middle of the capitals lies, in the font that is pushed now.
    private static float CapMiddle(float px)
    {
        ImFontBakedPtr baked = ImGui.GetFontBaked();
        ImFontGlyphPtr glyph = baked.IsNull() ? default : baked.FindGlyph('T');
        return glyph.IsNull() ? px * 0.66f : (glyph.Y0 + glyph.Y1) * 0.5f;
    }

    private static void DrawStyled(CountdownView view, CountdownOverlaySpec spec, string? note, bool noteRow, double time)
    {
        ConsoleStyle.EnsureInitialized();
        ImDrawListPtr list = ImGuiHelper.GetMainOverlayDrawList();
        ImGuiViewportPtr viewport = ImGui.GetMainViewport();
        float2 origin = viewport.Pos;
        float2 screen = viewport.Size;
        float picture = screen.Y / ReferenceHeight;
        float u = picture * (float)spec.Scale;
        float alpha = (float)view.Alpha;
        Look look = LookOf(spec.Style);
        CountdownStatus face = view.Face;
        bool after = CountdownText.IsAfterT0(face);
        string clock = CountdownText.Clock(view.Value, after);
        // "T-00:08" splits into the prefix "T-" and the digits "00:08".
        string prefix = clock[..2];
        string digits = clock[2..];
        string status = UiText.Render(CountdownText.Status(face));
        uint ink = StatusInk(face);

        float digitPx = look.Digits * u, notePx = look.Note * u, statusPx = notePx;
        float gap = 8f * u, pad = 16f * u, line = Math.Max(1f, look.Line * u);

        // The widths come from zeros, so nothing moves while the digits change.
        string shown = look.Prefix ? digits : clock;
        float digitsWidth, digitsHeight, inkTop, inkHeight, prefixWidth = 0f;
        ConsoleStyle.PushGaugeFont(digitPx);
        try
        {
            digitsWidth = ClockWidth(ZeroDigits(shown));
            digitsHeight = ImGui.CalcTextSize("0").Y;
            ConsoleStyle.GetGaugeInkExtents(digitPx, out inkTop, out inkHeight);
        }
        finally { ConsoleStyle.PopFont(); }

        // The prefix is half as high as the digits and centred on them.
        float prefixPx = inkHeight * 0.5f / MonoCapShare;
        if (look.Prefix)
        {
            PushMono(prefixPx);
            try
            {
                prefixWidth = ImGui.CalcTextSize(prefix).X;
            }
            finally { ConsoleStyle.PopFont(); }
        }

        float rowWidth = prefixWidth + (prefixWidth > 0f ? gap * 0.7f : 0f) + digitsWidth;
        float statusHeight, statusWidth, statusMiddle, dot;
        PushMono(statusPx);
        try
        {
            statusHeight = ImGui.CalcTextSize("0").Y;
            statusWidth = SpacedWidth(status, statusPx * 0.12f);
            statusMiddle = CapMiddle(statusPx);
        }
        finally { ConsoleStyle.PopFont(); }
        dot = statusPx * MonoCapShare * 0.62f;
        float statusRow = dot + gap * 0.8f + statusWidth;

        // The status line stands under the digits. A style with a progress line draws it beside the status, when there
        // is room for it.
        float lineRoom = rowWidth - statusRow - gap * 2f;
        bool showLine = look.Line > 0f && lineRoom >= gap * 4f;
        float blockWidth = Math.Max(Math.Max(rowWidth, statusRow), MinWidthPx * 0.7f * u);
        List<string> noteLines = new();
        float noteHeight = 0f;
        bool noteShown = note != null || noteRow;
        if (noteShown)
        {
            PushMono(notePx);
            try
            {
                noteHeight = ImGui.CalcTextSize("0").Y;
                if (note != null)
                    noteLines = WrapNote(note, Math.Max(blockWidth, screen.X * 0.3f));
            }
            finally { ConsoleStyle.PopFont(); }
        }

        float digitsBottom = inkTop + inkHeight;
        float blockHeight = digitsBottom + gap * 1.2f + statusHeight + (noteShown ? gap * 0.5f + noteHeight * Math.Max(noteLines.Count, 1) : 0f);

        bool top = spec.Position == CountdownPosition.Top;
        float edge = (look.Band ? 40f : EdgePx) * u;
        float topEdge = Program.DrawUI ? Math.Max(edge, TopUiEdgePx * picture) : edge;
        float outer = look.Panel ? pad : 0f;
        float y = top ? origin.Y + topEdge + outer - inkTop : origin.Y + screen.Y - edge - outer - blockHeight;
        // The rows line up on the side of a corner position, and on the middle otherwise.
        float align = spec.Position switch { CountdownPosition.BottomLeft => 0f, CountdownPosition.BottomRight => 1f, _ => 0.5f };
        float left = spec.Position switch
        {
            CountdownPosition.BottomLeft => origin.X + edge + outer,
            CountdownPosition.BottomRight => origin.X + screen.X - edge - outer - blockWidth,
            _ => origin.X + (screen.X - blockWidth) * 0.5f,
        };
        float X(float width) => left + (blockWidth - width) * align;

        if (look.Band)
            DrawBand(list, origin, screen, top, (blockHeight + edge * 2.2f) * 1.25f, alpha);
        if (look.Panel)
            DrawGlass(list, new float2(left - pad, y + inkTop - pad), new float2(left + blockWidth + pad, y + blockHeight + pad), u, alpha);

        float shadow = look.Shadow * alpha;
        float smallShadow = Math.Min(shadow * 1.5f, 1f);
        float rx = X(rowWidth);
        if (look.Prefix)
        {
            PushMono(prefixPx);
            try
            {
                float py = y + inkTop + inkHeight * 0.5f - CapMiddle(prefixPx);
                ShadowedText(list, new float2(rx, py), prefix, ConsoleStyle.ApplyAlpha(Muted, alpha), smallShadow, u, 0f);
            }
            finally { ConsoleStyle.PopFont(); }
        }

        ConsoleStyle.PushGaugeFont(digitPx);
        try
        {
            float2 at = new(rx + (prefixWidth > 0f ? prefixWidth + gap * 0.7f : 0f), y);
            if (shadow > 0f)
                foreach (float2 offset in ShadowOffsets(u))
                    DrawClockText(list, at + offset, shown, digitPx, ConsoleStyle.ApplyAlpha(Shadow, shadow * 0.32f));
            uint white = ConsoleStyle.ApplyAlpha(White, alpha);
            DrawClockText(list, at, shown, digitPx, white);
            if (look.Bold * digitPx > 0.3f)
                DrawClockText(list, at + new float2(look.Bold * digitPx, 0f), shown, digitPx, white);
        }
        finally { ConsoleStyle.PopFont(); }

        float cursor = y + digitsBottom + gap * 1.2f;

        // The dot of a hold blinks on the take time, so a render gives the same pictures at any frame rate.
        float dotAlpha = face == CountdownStatus.Hold ? (float)(0.55 + 0.45 * Math.Cos(2.0 * Math.PI * time / BlinkSeconds)) : 1f;
        float sx = showLine ? rx : X(statusRow);
        float middle = cursor + statusMiddle;
        float2 dotCenter = new(sx + dot * 0.5f, middle);
        if (shadow > 0f)
            list.AddCircleFilled(dotCenter + new float2(0f, u), dot * 0.5f + u, ConsoleStyle.ApplyAlpha(Shadow, shadow * 0.6f));
        list.AddCircleFilled(dotCenter, dot * 0.5f, ConsoleStyle.ApplyAlpha(ink, alpha * dotAlpha));
        PushMono(statusPx);
        try
        {
            SpacedText(list, new float2(sx + dot + gap * 0.8f, cursor), status, statusPx * 0.12f,
                ConsoleStyle.ApplyAlpha(look.Panel ? Muted : White, alpha), smallShadow, u);
        }
        finally { ConsoleStyle.PopFont(); }

        if (showLine)
        {
            float lx = sx + statusRow + gap * 2f;
            float lw = rx + rowWidth - lx;
            float ly = middle - line * 0.5f;
            float share = after ? 1f : (float)view.Progress;
            uint past = look.Band ? White : ink;
            if (shadow > 0f)
                list.AddRectFilled(new float2(lx, ly + u), new float2(lx + lw, ly + line + u), ConsoleStyle.ApplyAlpha(Shadow, shadow * 0.5f));
            list.AddRectFilled(new float2(lx, ly), new float2(lx + lw, ly + line), ConsoleStyle.ApplyAlpha(White, alpha * 0.28f), line * 0.5f);
            if (share > 0f)
                list.AddRectFilled(new float2(lx, ly), new float2(lx + lw * share, ly + line), ConsoleStyle.ApplyAlpha(past, alpha * 0.9f), line * 0.5f);
            if (!after && share > 0f)
                list.AddCircleFilled(new float2(lx + lw * share, middle), line * 1.6f, ConsoleStyle.ApplyAlpha(past, alpha));
        }

        cursor += statusHeight + gap * 0.5f;

        if (noteLines.Count == 0)
            return;
        cursor += gap;
        PushMono(notePx);
        try
        {
            foreach (string text in noteLines)
            {
                float width = ImGui.CalcTextSize(text).X;
                ShadowedText(list, new float2(X(width), cursor), text, ConsoleStyle.ApplyAlpha(look.Panel ? Muted : White, alpha), Math.Min(shadow * 1.5f, 1f), u, 0f);
                cursor += noteHeight;
            }
        }
        finally { ConsoleStyle.PopFont(); }
    }

    // A dark band along the edge of the picture that fades out towards the middle, as a broadcast lower third.
    private static void DrawBand(ImDrawListPtr list, float2 origin, float2 screen, bool top, float height, float alpha)
    {
        uint dark = ConsoleStyle.ApplyAlpha(Shadow, alpha * 0.58f);
        uint clear = ConsoleStyle.ApplyAlpha(Shadow, 0f);
        if (top)
            list.AddRectFilledMultiColor(origin, new float2(origin.X + screen.X, origin.Y + height), dark, dark, clear, clear);
        else
            list.AddRectFilledMultiColor(new float2(origin.X, origin.Y + screen.Y - height), origin + screen, clear, clear, dark, dark);
    }

    private static void DrawGlass(ImDrawListPtr list, float2 min, float2 max, float u, float alpha)
    {
        float rounding = 10f * u;
        float stroke = Math.Max(1f, u);
        list.AddRectFilled(min, max, ConsoleStyle.ApplyAlpha(0xFF14100Cu, alpha * 0.36f), rounding, ImDrawFlags.RoundCornersAll);
        list.AddRect(min, max, ConsoleStyle.ApplyAlpha(White, alpha * 0.22f), rounding, ImDrawFlags.RoundCornersAll, stroke);
        list.AddLine(new float2(min.X + rounding, min.Y + stroke), new float2(max.X - rounding, min.Y + stroke), ConsoleStyle.ApplyAlpha(White, alpha * 0.12f), stroke);
    }

    // Pushes the monospaced font at an exact pixel size, as ConsoleStyle.PushGaugeFont does for the gauge font.
    // A game build without the font falls back to the interface font.
    private static void PushMono(float px)
    {
        if (FontManager.Fonts.TryGetValue(MonoFont, out ImFontPtr font) && !font.IsNull())
        {
            ImGuiStylePtr style = ImGui.GetStyle();
            float scale = MathF.Max(0.01f, style.FontScaleMain * style.FontScaleDpi);
            ImGui.PushFont(font, MathF.Max(1f, MathF.Round(px)) / scale);
        }
        else
        {
            ConsoleStyle.PushLabelFont(px / Math.Max(ConsoleStyle.InterfaceFontSize, 1f));
        }
    }

    private static float SpacedWidth(string text, float spacing) =>
        text.Length == 0 ? 0f : ImGui.CalcTextSize(text).X + spacing * (text.Length - 1);

    private static void SpacedText(ImDrawListPtr list, float2 at, string text, float spacing, uint color, float shadow, float u)
    {
        float x = at.X;
        foreach (char c in text)
        {
            string glyph = c.ToString();
            ShadowedText(list, new float2(x, at.Y), glyph, color, shadow, u, 0f);
            x += ImGui.CalcTextSize(glyph).X + spacing;
        }
    }

    // A soft shadow from a few offset copies in a low alpha, and a second copy a little to the right for a bolder stroke.
    private static void ShadowedText(ImDrawListPtr list, float2 at, string text, uint color, float shadow, float u, float bold)
    {
        if (shadow > 0f)
        {
            uint dark = ConsoleStyle.ApplyAlpha(Shadow, shadow * 0.32f);
            foreach (float2 offset in ShadowOffsets(u))
                list.AddText(at + offset, dark, text);
        }

        list.AddText(at, color, text);
        if (bold > 0.3f)
            list.AddText(at + new float2(bold, 0f), color, text);
    }

    private static readonly float2[] ShadowSteps = [new(0f, 1f), new(1f, 1.5f), new(-1f, 1.5f), new(0f, 2.5f)];

    private static IEnumerable<float2> ShadowOffsets(float u)
    {
        float s = Math.Max(1f, u * 1.2f);
        foreach (float2 step in ShadowSteps)
            yield return step * s;
    }
}
