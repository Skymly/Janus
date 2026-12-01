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

let darkPalette =
    { Background = brush "#0E1114"
      Surface = brush "#14181D"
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

let lightPalette =
    { Background = brush "#FAF9F5"
      Surface = brush "#F2F2EC"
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

let current () = palette activeMode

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
        app.Resources["JanusTextBrush"] <- p.Text
        app.Resources["JanusMutedBrush"] <- p.Muted
        app.Resources["JanusSelectedBrush"] <- p.Selected
        app.Resources["JanusHoverBrush"] <- p.CardHover
        app.Resources["JanusAccentBrush"] <- p.Accent
        app.Resources["JanusAccentStrongBrush"] <- p.AccentStrong
        app.Resources["JanusLineBrush"] <- p.Line
        app.Resources["JanusLineStrongBrush"] <- p.LineStrong
        app.Resources["JanusCardBrush"] <- p.Card
        app.Resources["JanusSurfaceBrush"] <- p.Surface
        app.Resources["JanusSurfaceAltBrush"] <- p.SurfaceAlt
        app.Resources["JanusDangerBrush"] <- p.Danger
        app.Resources["JanusDangerSoftBrush"] <- p.DangerSoft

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
