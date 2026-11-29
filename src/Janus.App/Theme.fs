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
