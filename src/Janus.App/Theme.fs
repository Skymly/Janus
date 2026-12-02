module Janus.App.Theme

open Avalonia
open Avalonia.Media
open Avalonia.Styling

let brush (hex: string) = SolidColorBrush(Color.Parse hex)

type Mode =
    | Dark
    | Light

type Palette =
    { Background: SolidColorBrush
      Surface: SolidColorBrush
      SurfaceElevated: SolidColorBrush
      Pressed: SolidColorBrush
      RunningSoft: SolidColorBrush
      QueuedSoft: SolidColorBrush
      InfoSoft: SolidColorBrush
      Info: SolidColorBrush
      Warning: SolidColorBrush
      WarningSoft: SolidColorBrush
      Elevation: BoxShadow
      Shadow: SolidColorBrush
      SurfaceAlt: SolidColorBrush
      Card: SolidColorBrush
      CardHover: SolidColorBrush
      Selected: SolidColorBrush
      Line: SolidColorBrush
      LineStrong: SolidColorBrush
      Text: SolidColorBrush
      TextSecondary: SolidColorBrush
      Muted: SolidColorBrush
      Accent: SolidColorBrush
      AccentStrong: SolidColorBrush
      AccentSoft: SolidColorBrush
      UserBubble: SolidColorBrush
      UserBubbleBorder: SolidColorBrush
      ApprovalBg: SolidColorBrush
      ApprovalBorder: SolidColorBrush
      Danger: SolidColorBrush
      DangerSoft: SolidColorBrush
      DiffAddBg: SolidColorBrush
      DiffAddText: SolidColorBrush
      DiffDelBg: SolidColorBrush
      DiffDelText: SolidColorBrush
      CodeBg: SolidColorBrush
      InlineCodeBg: SolidColorBrush
      Scrim: SolidColorBrush
      RunningDot: SolidColorBrush
      QueuedDot: SolidColorBrush }

let private makeDark () =
    { Background = brush "#0E1114"
      Surface = brush "#14181D"
      SurfaceElevated = brush "#20272F"
      Pressed = brush "#304138"
      RunningSoft = brush "#183529"
      QueuedSoft = brush "#332C1D"
      InfoSoft = brush "#1B2C3A"
      Info = brush "#9BC6EA"
      Warning = brush "#EFBB64"
      WarningSoft = brush "#34291C"
      Elevation = BoxShadow(OffsetY = 8., Blur = 24., Color = Color.Parse "#66000000")
      Shadow = brush "#66000000"
      SurfaceAlt = brush "#1A2027"
      Card = brush "#171C22"
      CardHover = brush "#1F262F"
      Selected = brush "#1D352D"
      Line = brush "#252C35"
      LineStrong = brush "#343E4B"
      Text = brush "#E6EDF3"
      TextSecondary = brush "#B4C0CC"
      Muted = brush "#7D8A97"
      Accent = brush "#2E8B6E"
      AccentStrong = brush "#25735A"
      AccentSoft = brush "#182E27"
      UserBubble = brush "#1B2926"
      UserBubbleBorder = brush "#28403A"
      ApprovalBg = brush "#2C2314"
      ApprovalBorder = brush "#C68A2A"
      Danger = brush "#F06A6A"
      DangerSoft = brush "#331B1D"
      DiffAddBg = brush "#132B1E"
      DiffAddText = brush "#57D18B"
      DiffDelBg = brush "#31181B"
      DiffDelText = brush "#F47B7B"
      CodeBg = brush "#101419"
      InlineCodeBg = brush "#222933"
      Scrim = brush "#99000000"
      RunningDot = brush "#3FB984"
      QueuedDot = brush "#E3B341" }

let darkPalette = makeDark ()

let lightPalette =
    { Background = brush "#FAF9F5"
      Surface = brush "#F2F2EC"
      SurfaceElevated = brush "#FFFFFF"
      Pressed = brush "#C9DBCF"
      RunningSoft = brush "#E0F2E7"
      QueuedSoft = brush "#F7EDCE"
      InfoSoft = brush "#E5EEF6"
      Info = brush "#335F85"
      Warning = brush "#855514"
      WarningSoft = brush "#FFF1D2"
      Elevation = BoxShadow(OffsetY = 8., Blur = 24., Color = Color.Parse "#280F251A")
      Shadow = brush "#280F251A"
      SurfaceAlt = brush "#EAEAE2"
      Card = brush "#FFFFFF"
      CardHover = brush "#F4F5F0"
      Selected = brush "#DAE7DE"
      Line = brush "#D8DDD5"
      LineStrong = brush "#BEC6BC"
      Text = brush "#1E2B28"
      TextSecondary = brush "#3B4B46"
      Muted = brush "#5F6E67"
      Accent = brush "#245A48"
      AccentStrong = brush "#1B4638"
      AccentSoft = brush "#E4EFE9"
      UserBubble = brush "#E6EFE8"
      UserBubbleBorder = brush "#C9DDD0"
      ApprovalBg = brush "#FFF4DB"
      ApprovalBorder = brush "#A66814"
      Danger = brush "#AA3D30"
      DangerSoft = brush "#FCEAE8"
      DiffAddBg = brush "#E6F6EC"
      DiffAddText = brush "#1B6E3C"
      DiffDelBg = brush "#FDECEC"
      DiffDelText = brush "#B42318"
      CodeBg = brush "#F4F5F0"
      InlineCodeBg = brush "#E7EAE4"
      Scrim = brush "#55000000"
      RunningDot = brush "#245A48"
      QueuedDot = brush "#B7791F" }

let palette mode =
    match mode with
    | Dark -> darkPalette
    | Light -> lightPalette

let mutable activeMode = Dark

// Native panes and open dialogs keep these brush instances for their entire lifetime.
let private livePalette = makeDark ()

let current () = if isNull Application.Current then palette activeMode else livePalette

let private tokens p =
    [ "Background", p.Background
      "Surface", p.Surface
      "SurfaceElevated", p.SurfaceElevated
      "Pressed", p.Pressed
      "RunningSoft", p.RunningSoft
      "QueuedSoft", p.QueuedSoft
      "InfoSoft", p.InfoSoft
      "Info", p.Info
      "Warning", p.Warning
      "WarningSoft", p.WarningSoft
      "Shadow", p.Shadow
      "SurfaceAlt", p.SurfaceAlt
      "Card", p.Card
      "CardHover", p.CardHover
      "Selected", p.Selected
      "Line", p.Line
      "LineStrong", p.LineStrong
      "Text", p.Text
      "TextSecondary", p.TextSecondary
      "Muted", p.Muted
      "Accent", p.Accent
      "AccentStrong", p.AccentStrong
      "AccentSoft", p.AccentSoft
      "UserBubble", p.UserBubble
      "UserBubbleBorder", p.UserBubbleBorder
      "ApprovalBg", p.ApprovalBg
      "ApprovalBorder", p.ApprovalBorder
      "Danger", p.Danger
      "DangerSoft", p.DangerSoft
      "DiffAddBg", p.DiffAddBg
      "DiffAddText", p.DiffAddText
      "DiffDelBg", p.DiffDelBg
      "DiffDelText", p.DiffDelText
      "CodeBg", p.CodeBg
      "InlineCodeBg", p.InlineCodeBg
      "Scrim", p.Scrim
      "RunningDot", p.RunningDot
      "QueuedDot", p.QueuedDot ]

let headerHeight = 48.
let cardRadius = 10.
let controlRadius = 7.
let gap = 8.
let captionSize = 12.
let bodySize = 14.


let applyToApplication (mode: Mode) =
    activeMode <- mode
    match Application.Current with
    | null -> ()
    | app ->
        let p = palette mode
        app.RequestedThemeVariant <-
            match mode with
            | Dark -> ThemeVariant.Dark
            | Light -> ThemeVariant.Light
        for (key, source), (_, live) in List.zip (tokens p) (tokens livePalette) do
            live.Color <- source.Color
            app.Resources["Janus" + key + "Brush"] <- live
        let accent = p.Accent.Color
        let halo = BoxShadow(Spread = 2., Color = Color.FromArgb(42uy, accent.R, accent.G, accent.B))
        app.Resources["JanusFocusShadow"] <- BoxShadows(halo)
        app.Resources["JanusHoverBrush"] <- livePalette.CardHover

let background = lightPalette.Background
let panel = lightPalette.Surface
let card = lightPalette.Card
let selected = lightPalette.Selected
let line = lightPalette.Line
let text = lightPalette.Text
let muted = lightPalette.Muted
let accent = lightPalette.Accent
let accentStrong = lightPalette.AccentStrong
let user = lightPalette.UserBubble
let approval = lightPalette.ApprovalBg
let approvalLine = lightPalette.ApprovalBorder
let danger = lightPalette.Danger
let ok = accent

let ui = FontFamily.Parse("Segoe UI Variable Text, Inter, Segoe UI, Microsoft YaHei UI, sans-serif")
let display = FontFamily.Parse("Segoe UI Variable Display, Inter, Segoe UI, Microsoft YaHei UI, sans-serif")
let mono = FontFamily.Parse("Cascadia Code, Consolas, Menlo, monospace")

let sortGlyph = PathGeometry.Parse("M4,2 L4,14 M1,5 L4,2 7,5 M12,14 L12,2 M9,11 L12,14 15,11")
let filtersGlyph = PathGeometry.Parse("M1,3 H15 M3,8 H13 M6,13 H10")
let groupsGlyph = PathGeometry.Parse("M2,2 H7 V7 H2 Z M10,2 H15 V7 H10 Z M2,10 H7 V15 H2 Z M10,10 H15 V15 H10 Z")
let propertiesGlyph = PathGeometry.Parse("M1,8 Q8,-2 15,8 Q8,18 1,8 Z M10,8 A2,2 0 1 1 6,8 A2,2 0 1 1 10,8")

let clockGlyph = PathGeometry.Parse("M14,8 A6,6 0 1 1 2,8 A6,6 0 1 1 14,8 Z M8,4 V8 L11,10")
let statusGlyph = PathGeometry.Parse("M1,8 H4 L6,3 9,13 11,8 H15")
let modeGlyph = PathGeometry.Parse("M2,5 H14 V13 H2 Z M8,2 V5 M5,8 V10 M11,8 V10")
let folderGlyph = PathGeometry.Parse("M1,4 H6 L8,6 H15 L13,13 H1 Z")
let turnsGlyph = PathGeometry.Parse("M2,2 H14 V11 H7 L3,14 V11 H2 Z")
let forkGlyph = PathGeometry.Parse("M4,3 V14 M4,11 C4,7 12,8 12,3 M10,5 L12,3 14,5")
