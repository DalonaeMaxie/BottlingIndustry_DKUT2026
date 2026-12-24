using UnityEngine;

/// <summary>
/// Shared dark-slate industrial SCADA styling for IMGUI desktop workspaces.
/// Uses cached 9-slice SDF rounded textures so no external assets or scene wiring are needed.
/// </summary>
public static class IndustrialUiTheme
{
    // Core dark slate surfaces
    public static readonly Color BackdropColor      = new Color(0.039f, 0.059f, 0.102f, 0.88f);
    public static readonly Color SurfaceWindow      = new Color(0.059f, 0.090f, 0.165f, 0.96f);
    public static readonly Color SurfaceCard        = new Color(0.118f, 0.161f, 0.231f, 0.96f);
    public static readonly Color SurfaceCardHover   = new Color(0.149f, 0.204f, 0.286f, 0.98f);
    public static readonly Color SurfaceField       = new Color(0.075f, 0.110f, 0.173f, 0.98f);
    public static readonly Color BorderSubtle       = new Color(0.200f, 0.255f, 0.333f, 0.95f);
    public static readonly Color BorderStrong       = new Color(0.278f, 0.333f, 0.412f, 1.00f);

    // Typography
    public static readonly Color TextPrimary        = new Color(0.973f, 0.980f, 0.988f, 1.00f);
    public static readonly Color TextSecondary      = new Color(0.796f, 0.835f, 0.882f, 1.00f);
    public static readonly Color TextMuted          = new Color(0.580f, 0.639f, 0.722f, 1.00f);

    // Semantic role & status accents
    public static readonly Color AccentStudent      = new Color(0.055f, 0.647f, 0.914f, 1.00f); // Cyan-Blue
    public static readonly Color AccentEducator     = new Color(0.063f, 0.725f, 0.506f, 1.00f); // Emerald
    public static readonly Color AccentProfessional = new Color(0.961f, 0.620f, 0.043f, 1.00f); // Amber
    public static readonly Color AccentEnterprise   = new Color(0.388f, 0.400f, 0.945f, 1.00f); // Indigo
    public static readonly Color AccentDeveloper    = new Color(0.545f, 0.361f, 0.965f, 1.00f); // Violet
    public static readonly Color StatusError        = new Color(0.937f, 0.267f, 0.267f, 1.00f); // Signal Red

    public static GUIStyle Backdrop { get; private set; }
    public static GUIStyle Window { get; private set; }
    public static GUIStyle TopBar { get; private set; }
    public static GUIStyle Card { get; private set; }
    public static GUIStyle CardSubtle { get; private set; }
    public static GUIStyle Field { get; private set; }
    public static GUIStyle Title { get; private set; }
    public static GUIStyle Heading { get; private set; }
    public static GUIStyle SectionLabel { get; private set; }
    public static GUIStyle Body { get; private set; }
    public static GUIStyle BodyBold { get; private set; }
    public static GUIStyle BodyWrap { get; private set; }
    public static GUIStyle Muted { get; private set; }
    public static GUIStyle MutedWrap { get; private set; }
    public static GUIStyle Mono { get; private set; }
    public static GUIStyle Button { get; private set; }
    public static GUIStyle ButtonNoWrap { get; private set; }
    public static GUIStyle PrimaryButton { get; private set; }
    public static GUIStyle SuccessButton { get; private set; }
    public static GUIStyle DangerButton { get; private set; }
    public static GUIStyle ProgressTrack { get; private set; }
    public static GUIStyle ProgressFill { get; private set; }
    public static GUIStyle WhitePillStyle { get; private set; }

    private static bool initialized;
    private static Texture2D backdropTex;
    private static Texture2D windowTex;
    private static Texture2D cardTex;
    private static Texture2D fieldTex;
    private static Texture2D pillTex;
    private static Texture2D dotTex;
    private static Texture2D solidWhiteTex;
    private static Texture2D progressTrackTex;
    private static Texture2D progressFillTex;

    public static void EnsureInitialized()
    {
        if (initialized && windowTex != null && cardTex != null && pillTex != null)
            return;

        backdropTex      = CreateSolidTexture("UI_Backdrop", BackdropColor);
        solidWhiteTex    = CreateSolidTexture("UI_White", Color.white);
        windowTex        = CreateRoundedTexture("UI_Window", 32, 10, SurfaceWindow, BorderSubtle, 1.1f);
        cardTex          = CreateRoundedTexture("UI_Card", 32, 8, SurfaceCard, BorderSubtle, 1.0f);
        fieldTex         = CreateRoundedTexture("UI_Field", 24, 6, SurfaceField, BorderStrong, 1.0f);
        pillTex          = CreateRoundedTexture("UI_Pill", 24, 9, Color.white, Color.white, 0f);
        dotTex           = CreateCircleTexture("UI_Dot", 16);
        progressTrackTex = CreateRoundedTexture("UI_ProgTrack", 16, 3, new Color(0.16f, 0.21f, 0.29f, 1f), Color.clear, 0f);
        progressFillTex  = CreateRoundedTexture("UI_ProgFill", 16, 3, Color.white, Color.clear, 0f);

        var pad10 = new RectOffset(10, 10, 10, 10);
        var pad8  = new RectOffset(8, 8, 8, 8);
        var pad6  = new RectOffset(6, 6, 6, 6);
        var pad3  = new RectOffset(3, 3, 3, 3);

        Backdrop = new GUIStyle(GUI.skin.box) { normal = { background = backdropTex }, border = new RectOffset(0, 0, 0, 0) };
        Window = new GUIStyle(GUI.skin.box) { normal = { background = windowTex }, border = pad10, padding = new RectOffset(16, 16, 14, 14) };
        TopBar = new GUIStyle(GUI.skin.box) { normal = { background = windowTex }, border = pad10, padding = new RectOffset(10, 10, 6, 6) };
        Card = new GUIStyle(GUI.skin.box) { normal = { background = cardTex }, border = pad8, padding = new RectOffset(14, 14, 12, 12) };
        CardSubtle = new GUIStyle(GUI.skin.box) { normal = { background = fieldTex }, border = pad6, padding = new RectOffset(10, 10, 8, 8) };

        Field = new GUIStyle(GUI.skin.textField)
        {
            normal = { background = fieldTex, textColor = TextPrimary },
            hover = { background = fieldTex, textColor = TextPrimary },
            focused = { background = CreateRoundedTexture("UI_FieldFocus", 24, 6, SurfaceField, AccentStudent, 1.3f), textColor = TextPrimary },
            border = pad6,
            padding = new RectOffset(9, 9, 5, 5),
            fontSize = 12,
            alignment = TextAnchor.MiddleLeft
        };

        Title = new GUIStyle(GUI.skin.label) { fontSize = 21, fontStyle = FontStyle.Bold, normal = { textColor = TextPrimary }, wordWrap = false };
        Heading = new GUIStyle(GUI.skin.label) { fontSize = 15, fontStyle = FontStyle.Bold, normal = { textColor = TextPrimary }, wordWrap = false };
        SectionLabel = new GUIStyle(GUI.skin.label) { fontSize = 10, fontStyle = FontStyle.Bold, normal = { textColor = TextMuted }, wordWrap = false };
        Body = new GUIStyle(GUI.skin.label) { fontSize = 12, richText = true, normal = { textColor = TextPrimary }, wordWrap = false, alignment = TextAnchor.MiddleLeft };
        BodyBold = new GUIStyle(Body) { fontStyle = FontStyle.Bold };
        BodyWrap = new GUIStyle(Body) { wordWrap = true, alignment = TextAnchor.UpperLeft };
        Muted = new GUIStyle(GUI.skin.label) { fontSize = 11, richText = true, normal = { textColor = TextMuted }, wordWrap = false, alignment = TextAnchor.MiddleLeft };
        MutedWrap = new GUIStyle(Muted) { wordWrap = true, alignment = TextAnchor.UpperLeft };
        Mono = new GUIStyle(Muted) { fontSize = 11, normal = { textColor = TextSecondary } };

        Button = CreateButtonStyle(SurfaceCard, SurfaceCardHover, BorderStrong, TextPrimary, 12, true);
        ButtonNoWrap = CreateButtonStyle(SurfaceCard, SurfaceCardHover, BorderStrong, TextPrimary, 12, false);
        PrimaryButton = CreateButtonStyle(AccentStudent, new Color(0.22f, 0.74f, 0.97f, 1f), AccentStudent, Color.white, 12, false);
        SuccessButton = CreateButtonStyle(new Color(0.05f, 0.52f, 0.37f, 1f), AccentEducator, AccentEducator, Color.white, 12, false);
        DangerButton = CreateButtonStyle(new Color(0.55f, 0.14f, 0.16f, 1f), StatusError, StatusError, Color.white, 12, false);

        ProgressTrack = new GUIStyle(GUI.skin.box) { normal = { background = progressTrackTex }, border = pad3 };
        ProgressFill = new GUIStyle(GUI.skin.box) { normal = { background = progressFillTex }, border = pad3 };
        WhitePillStyle = new GUIStyle(GUI.skin.box) { normal = { background = pillTex }, border = new RectOffset(9, 9, 9, 9) };

        initialized = true;
    }

    public static GUIStyle CreateButtonStyle(Color normalBg, Color hoverBg, Color borderColor, Color textColor, int fontSize, bool wordWrap)
    {
        Texture2D norm = CreateRoundedTexture("UI_BtnN", 24, 6, normalBg, borderColor, 1.0f);
        Texture2D hov  = CreateRoundedTexture("UI_BtnH", 24, 6, hoverBg, Color.Lerp(borderColor, Color.white, 0.25f), 1.0f);
        Texture2D act  = CreateRoundedTexture("UI_BtnA", 24, 6, Color.Lerp(normalBg, Color.black, 0.18f), borderColor, 1.0f);

        return new GUIStyle(GUI.skin.button)
        {
            normal = { background = norm, textColor = textColor },
            hover = { background = hov, textColor = Color.white },
            active = { background = act, textColor = Color.white },
            focused = { background = norm, textColor = textColor },
            border = new RectOffset(6, 6, 6, 6),
            padding = new RectOffset(10, 10, 4, 4),
            margin = new RectOffset(2, 2, 2, 2),
            fontSize = fontSize,
            fontStyle = FontStyle.Bold,
            wordWrap = wordWrap,
            alignment = TextAnchor.MiddleCenter
        };
    }

    public static void DrawAccentStrip(Rect rect, Color color, float thickness = 3f)
    {
        EnsureInitialized();
        Color prev = GUI.color;
        GUI.color = color;
        GUI.DrawTexture(new Rect(rect.x + 6f, rect.y + 1f, Mathf.Max(0f, rect.width - 12f), thickness), solidWhiteTex);
        GUI.color = prev;
    }

    public static void DrawStatusDot(Rect rect, Color color)
    {
        EnsureInitialized();
        Color prev = GUI.color;
        GUI.color = color;
        GUI.DrawTexture(rect, dotTex, ScaleMode.ScaleToFit);
        GUI.color = prev;
    }

    public static void DrawBadge(Rect rect, string text, Color bgColor, Color textColor)
    {
        EnsureInitialized();
        Color prev = GUI.color;
        GUI.color = bgColor;
        GUI.Box(rect, GUIContent.none, WhitePillStyle);
        GUI.color = prev;

        var style = new GUIStyle(SectionLabel)
        {
            alignment = TextAnchor.MiddleCenter,
            normal = { textColor = textColor },
            fontSize = 10
        };
        GUI.Label(rect, text, style);
    }

    public static void DrawProgressBar(Rect rect, float normalized, Color fillColor)
    {
        EnsureInitialized();
        normalized = Mathf.Clamp01(normalized);
        GUI.Box(rect, GUIContent.none, ProgressTrack);
        if (normalized > 0.002f)
        {
            Color prev = GUI.color;
            GUI.color = fillColor;
            float w = Mathf.Max(6f, rect.width * normalized);
            GUI.Box(new Rect(rect.x, rect.y, Mathf.Min(rect.width, w), rect.height), GUIContent.none, ProgressFill);
            GUI.color = prev;
        }
    }

    public static string TruncateMiddle(string value, int startChars = 6, int endChars = 4)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= startChars + endChars + 3)
            return value ?? string.Empty;
        return value.Substring(0, startChars) + "…" + value.Substring(value.Length - endChars);
    }

    private static Texture2D CreateSolidTexture(string name, Color color)
    {
        var tex = new Texture2D(1, 1, TextureFormat.RGBA32, false) { name = name, hideFlags = HideFlags.HideAndDontSave };
        tex.SetPixel(0, 0, color);
        tex.Apply();
        return tex;
    }

    private static Texture2D CreateCircleTexture(string name, int size)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = name, hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp
        };
        float c = (size - 1) * 0.5f;
        float r = c - 1f;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float d = Vector2.Distance(new Vector2(x, y), new Vector2(c, c)) - r;
                float a = Mathf.Clamp01(0.5f - d);
                tex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
            }
        tex.Apply();
        return tex;
    }

    private static Texture2D CreateRoundedTexture(string name, int size, int radius, Color fill, Color border, float borderThickness)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = name, hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp
        };
        float c = (size - 1) * 0.5f;
        float h = c - 0.5f;
        float r = Mathf.Max(0f, radius - 1f);

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = Mathf.Abs(x - c) - (h - r);
                float dy = Mathf.Abs(y - c) - (h - r);
                float dist = new Vector2(Mathf.Max(dx, 0f), Mathf.Max(dy, 0f)).magnitude + Mathf.Min(Mathf.Max(dx, dy), 0f) - r;
                float outerAlpha = Mathf.Clamp01(0.5f - dist);
                if (outerAlpha <= 0f)
                {
                    tex.SetPixel(x, y, Color.clear);
                    continue;
                }

                float borderFactor = (borderThickness > 0f && border.a > 0f)
                    ? Mathf.Clamp01(dist + borderThickness + 0.5f)
                    : 0f;

                Color rgb = Color.Lerp(fill, border, borderFactor);
                rgb.a = outerAlpha * Mathf.Lerp(fill.a, border.a, borderFactor);
                tex.SetPixel(x, y, rgb);
            }
        }
        tex.Apply();
        return tex;
    }
}