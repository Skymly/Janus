module Janus.App.Theme

open Avalonia.Media

let brush (hex: string) = SolidColorBrush(Color.Parse hex)

let background = brush "#FAF9F5"
let panel = brush "#F0F0E9"
let card = brush "#FFFFFF"
let selected = brush "#DAE7DE"
let line = brush "#D6DBD3"
let text = brush "#202E2B"
let muted = brush "#56655E"
let accent = brush "#245A48"
let accentStrong = brush "#1B4638"
let user = brush "#E6EFE8"
let approval = brush "#FFF2D6"
let approvalLine = brush "#915B12"
let danger = brush "#AA3D30"
let ok = accent
let ui = FontFamily.Parse("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI, sans-serif")
let display = FontFamily.Parse("Georgia, Cambria, Microsoft YaHei UI, serif")
let mono = FontFamily.Parse("Cascadia Code, Consolas, Menlo, monospace")
