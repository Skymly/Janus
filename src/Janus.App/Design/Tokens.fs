module Janus.App.Theme

open Avalonia
open Avalonia.Media
open Avalonia.Media.Immutable
open Avalonia.Styling

// Projection may initialize either palette on a worker before a Dispatcher exists.
let brush (hex: string) = ImmutableSolidColorBrush(Color.Parse hex)

type Mode =
    | Dark
    | Light

type TypeScaleStep =
    { Size: float
      Weight: FontWeight
      LineHeight: float }

type Palette =
    { CanvasBg: ImmutableSolidColorBrush
      SidebarBg: ImmutableSolidColorBrush
      SurfaceRaised: ImmutableSolidColorBrush
      SurfaceHover: ImmutableSolidColorBrush
      SurfacePressed: ImmutableSolidColorBrush
      SurfaceSelected: ImmutableSolidColorBrush
      SurfaceOverlay: ImmutableSolidColorBrush
      CodeBg: ImmutableSolidColorBrush
      InlineCodeBg: ImmutableSolidColorBrush
      BorderHairline: ImmutableSolidColorBrush
      BorderSubtle: ImmutableSolidColorBrush
      BorderStrong: ImmutableSolidColorBrush
      TextPrimary: ImmutableSolidColorBrush
      TextSecondary: ImmutableSolidColorBrush
      TextMuted: ImmutableSolidColorBrush
      TextDisabled: ImmutableSolidColorBrush
      TextOnAccent: ImmutableSolidColorBrush
      Accent: ImmutableSolidColorBrush
      AccentHover: ImmutableSolidColorBrush
      AccentSoft: ImmutableSolidColorBrush
      UserBubbleBg: ImmutableSolidColorBrush
      Success: ImmutableSolidColorBrush
      SuccessSoft: ImmutableSolidColorBrush
      Running: ImmutableSolidColorBrush
      RunningSoft: ImmutableSolidColorBrush
      Warning: ImmutableSolidColorBrush
      WarningSoft: ImmutableSolidColorBrush
      ApprovalBg: ImmutableSolidColorBrush
      ApprovalBorder: ImmutableSolidColorBrush
      Danger: ImmutableSolidColorBrush
      DangerSoft: ImmutableSolidColorBrush
      DiffAddBg: ImmutableSolidColorBrush
      DiffAddText: ImmutableSolidColorBrush
      DiffDelBg: ImmutableSolidColorBrush
      DiffDelText: ImmutableSolidColorBrush
      Scrim: ImmutableSolidColorBrush
      ShadowOverlay: BoxShadows
      ShadowComposer: BoxShadows
      FocusRing: BoxShadows }
    member x.Elevation = x.ShadowOverlay[0]
    member x.Background = x.CanvasBg
    member x.Surface = x.SidebarBg
    member x.SurfaceElevated = x.SurfaceRaised
    member x.Pressed = x.SurfacePressed
    member x.QueuedSoft = x.WarningSoft
    member x.InfoSoft = x.AccentSoft
    member x.Info = x.Accent
    member x.SurfaceAlt = x.SurfaceHover
    member x.Card = x.SurfaceRaised
    member x.CardHover = x.SurfaceHover
    member x.Selected = x.SurfaceSelected
    member x.Line = x.BorderSubtle
    member x.LineStrong = x.BorderStrong
    member x.Text = x.TextPrimary
    member x.Muted = x.TextMuted
    member x.AccentStrong = x.AccentHover
    member x.UserBubble = x.UserBubbleBg
    member x.UserBubbleBorder = x.BorderSubtle
    member x.RunningDot = x.Running
    member x.QueuedDot = x.Warning

let private shadow (offsetY: float) (blur: float) (color: string) =
    BoxShadows(BoxShadow(OffsetY = offsetY, Blur = blur, Color = Color.Parse color))

let private focusRing (accent: string) =
    let c = Color.Parse accent
    BoxShadows(BoxShadow(Spread = 2., Color = Color.FromArgb(56uy, c.R, c.G, c.B)))

let private makePalette dark =
    if dark then
        { CanvasBg = brush "#151619"
          SidebarBg = brush "#111214"
          SurfaceRaised = brush "#1E2025"
          SurfaceHover = brush "#252830"
          SurfacePressed = brush "#2D313B"
          SurfaceSelected = brush "#262A34"
          SurfaceOverlay = brush "#22252C"
          CodeBg = brush "#121317"
          InlineCodeBg = brush "#262932"
          BorderHairline = brush "#22242B"
          BorderSubtle = brush "#2B2E37"
          BorderStrong = brush "#3B404D"
          TextPrimary = brush "#ECEEF2"
          TextSecondary = brush "#A7AEBC"
          TextMuted = brush "#727988"
          TextDisabled = brush "#4E5462"
          TextOnAccent = brush "#FFFFFF"
          Accent = brush "#3B82F6"
          AccentHover = brush "#2563EB"
          AccentSoft = brush "#1A2740"
          UserBubbleBg = brush "#262932"
          Success = brush "#34D399"
          SuccessSoft = brush "#132B24"
          Running = brush "#60A5FA"
          RunningSoft = brush "#17253D"
          Warning = brush "#F59E0B"
          WarningSoft = brush "#2E2313"
          ApprovalBg = brush "#261F14"
          ApprovalBorder = brush "#A16207"
          Danger = brush "#F87171"
          DangerSoft = brush "#331B1E"
          DiffAddBg = brush "#13291E"
          DiffAddText = brush "#4ADE80"
          DiffDelBg = brush "#30171B"
          DiffDelText = brush "#F87171"
          Scrim = brush "#80000000"
          ShadowOverlay = shadow 10. 28. "#66000000"
          ShadowComposer = shadow 4. 16. "#38000000"
          FocusRing = focusRing "#3B82F6" }
    else
        { CanvasBg = brush "#FFFFFF"
          SidebarBg = brush "#F7F7F9"
          SurfaceRaised = brush "#FFFFFF"
          SurfaceHover = brush "#EFEFF3"
          SurfacePressed = brush "#E4E6EC"
          SurfaceSelected = brush "#EAECEF"
          SurfaceOverlay = brush "#FFFFFF"
          CodeBg = brush "#F5F6F8"
          InlineCodeBg = brush "#EDEEF2"
          BorderHairline = brush "#E7E8EC"
          BorderSubtle = brush "#DCDDE4"
          BorderStrong = brush "#C5C8D2"
          TextPrimary = brush "#16181D"
          TextSecondary = brush "#4B5160"
          TextMuted = brush "#7A8191"
          TextDisabled = brush "#B0B6C3"
          TextOnAccent = brush "#FFFFFF"
          Accent = brush "#2563EB"
          AccentHover = brush "#1D4ED8"
          AccentSoft = brush "#EBF2FF"
          UserBubbleBg = brush "#F0F2F6"
          Success = brush "#059669"
          SuccessSoft = brush "#E6F7F0"
          Running = brush "#2563EB"
          RunningSoft = brush "#EBF2FF"
          Warning = brush "#B45309"
          WarningSoft = brush "#FEF3DC"
          ApprovalBg = brush "#FFF8E8"
          ApprovalBorder = brush "#D97706"
          Danger = brush "#DC2626"
          DangerSoft = brush "#FEECEC"
          DiffAddBg = brush "#E6F7ED"
          DiffAddText = brush "#15803D"
          DiffDelBg = brush "#FDECEC"
          DiffDelText = brush "#B91C1C"
          Scrim = brush "#48000000"
          ShadowOverlay = shadow 8. 24. "#22101828"
          ShadowComposer = shadow 2. 12. "#14101828"
          FocusRing = focusRing "#2563EB" }

let darkPalette = makePalette true
let lightPalette = makePalette false

let palette mode =
    match mode with
    | Dark -> darkPalette
    | Light -> lightPalette

let mutable activeMode = Dark
let current () = palette activeMode

let ui = FontFamily.Parse("Segoe UI Variable Text, Inter, Segoe UI, Microsoft YaHei UI, sans-serif")
let display = FontFamily.Parse("Segoe UI Variable Display, Inter, Segoe UI, Microsoft YaHei UI, sans-serif")
let mono = FontFamily.Parse("Cascadia Code, JetBrains Mono, Consolas, Menlo, monospace")

let typeScaleDisplay = { Size = 24.; Weight = FontWeight.SemiBold; LineHeight = 32. }
let typeScaleTitle = { Size = 15.; Weight = FontWeight.SemiBold; LineHeight = 22. }
let typeScaleSection = { Size = 13.; Weight = FontWeight.SemiBold; LineHeight = 18. }
let typeScaleBody = { Size = 14.; Weight = FontWeight.Regular; LineHeight = 22. }
let typeScaleControl = { Size = 13.; Weight = FontWeight.Medium; LineHeight = 18. }
let typeScaleCaption = { Size = 12.; Weight = FontWeight.Regular; LineHeight = 17. }
let typeScaleMicro = { Size = 11.; Weight = FontWeight.Regular; LineHeight = 15. }
let typeScaleMono = { Size = 12.; Weight = FontWeight.Regular; LineHeight = 18. }

let Space1 = 4.
let Space2 = 8.
let Space3 = 12.
let Space4 = 16.
let Space5 = 20.
let Space6 = 24.

let RadiusXs = 4.
let RadiusSm = 6.
let RadiusMd = 8.
let RadiusLg = 12.
let RadiusBubble = 16.
let RadiusComposer = 18.
let RadiusFull = 999.

let headerHeight = 40.
// Reserve three Fluent caption buttons and the gap to app controls on Windows.
let windowsCaptionInset = 3. * 47. + Space3
let cardRadius = RadiusLg
let controlRadius = RadiusMd
let gap = Space2
let captionSize = typeScaleCaption.Size
let bodySize = typeScaleBody.Size

let private canonicalTokens (p: Palette) =
    [ "CanvasBg", p.CanvasBg
      "SidebarBg", p.SidebarBg
      "SurfaceRaised", p.SurfaceRaised
      "SurfaceHover", p.SurfaceHover
      "SurfacePressed", p.SurfacePressed
      "SurfaceSelected", p.SurfaceSelected
      "SurfaceOverlay", p.SurfaceOverlay
      "CodeBg", p.CodeBg
      "InlineCodeBg", p.InlineCodeBg
      "BorderHairline", p.BorderHairline
      "BorderSubtle", p.BorderSubtle
      "BorderStrong", p.BorderStrong
      "TextPrimary", p.TextPrimary
      "TextSecondary", p.TextSecondary
      "TextMuted", p.TextMuted
      "TextDisabled", p.TextDisabled
      "TextOnAccent", p.TextOnAccent
      "Accent", p.Accent
      "AccentHover", p.AccentHover
      "AccentSoft", p.AccentSoft
      "UserBubbleBg", p.UserBubbleBg
      "Success", p.Success
      "SuccessSoft", p.SuccessSoft
      "Running", p.Running
      "RunningSoft", p.RunningSoft
      "Warning", p.Warning
      "WarningSoft", p.WarningSoft
      "ApprovalBg", p.ApprovalBg
      "ApprovalBorder", p.ApprovalBorder
      "Danger", p.Danger
      "DangerSoft", p.DangerSoft
      "DiffAddBg", p.DiffAddBg
      "DiffAddText", p.DiffAddText
      "DiffDelBg", p.DiffDelBg
      "DiffDelText", p.DiffDelText
      "Scrim", p.Scrim ]

let private legacyAliases (p: Palette) =
    [ "Background", p.CanvasBg
      "Surface", p.SidebarBg
      "SurfaceElevated", p.SurfaceRaised
      "Pressed", p.SurfacePressed
      "QueuedSoft", p.WarningSoft
      "InfoSoft", p.AccentSoft
      "Info", p.Accent
      "SurfaceAlt", p.SurfaceHover
      "Card", p.SurfaceRaised
      "CardHover", p.SurfaceHover
      "Selected", p.SurfaceSelected
      "Line", p.BorderSubtle
      "LineStrong", p.BorderStrong
      "Text", p.TextPrimary
      "Muted", p.TextMuted
      "AccentStrong", p.AccentHover
      "UserBubble", p.UserBubbleBg
      "UserBubbleBorder", p.BorderSubtle
      "RunningDot", p.Running
      "QueuedDot", p.Warning
      "Hover", p.SurfaceHover ]

let private writeResourceValues (resources: Controls.IResourceDictionary) (mode: Mode) =
    let p = palette mode
    for key, value in canonicalTokens p @ legacyAliases p do
        resources["Janus" + key + "Brush"] <- value
    resources["JanusShadowOverlay"] <- p.ShadowOverlay
    resources["JanusShadowComposer"] <- p.ShadowComposer
    resources["JanusFocusRing"] <- p.FocusRing
    resources["JanusFocusShadow"] <- p.FocusRing
    resources["JanusUiFont"] <- ui
    resources["JanusTextPrimaryColor"] <- p.TextPrimary.Color
    let selectionAlpha = match mode with Dark -> 102uy | Light -> 76uy
    let accent = p.Accent.Color
    resources["JanusSelectionBgBrush"] <- ImmutableSolidColorBrush(Color.FromArgb(selectionAlpha, accent.R, accent.G, accent.B))

let applyResourceValues (resources: Controls.IResourceDictionary) (mode: Mode) =
    writeResourceValues resources mode

let applyResources (app: Application) (mode: Mode) =
    activeMode <- mode
    app.RequestedThemeVariant <-
        match mode with
        | Dark -> ThemeVariant.Dark
        | Light -> ThemeVariant.Light
    writeResourceValues app.Resources mode

let applyToApplication (mode: Mode) =
    match Application.Current with
    | null -> activeMode <- mode
    | app -> applyResources app mode
