module Janus.App.Theme

open Avalonia.Media

let brush (hex: string) = SolidColorBrush(Color.Parse hex)

let background = brush "#101216"
let panel = brush "#161A20"
let card = brush "#1E242C"
let selected = brush "#243044"
let line = brush "#343B45"
let text = brush "#F2F5F8"
let muted = brush "#9AA3AE"
let accent = brush "#7EC2FF"
let user = brush "#1C3F66"
let agent = brush "#222830"
let thought = brush "#2A2436"
let command = brush "#332E1C"
let file = brush "#173328"
let tool = brush "#17333A"
let plan = brush "#182A3A"
let compact = brush "#262626"
let approval = brush "#3D2A14"
let approvalMuted = brush "#2E261C"
let approvalLine = brush "#E0A050"
let danger = brush "#E98989"
let ok = brush "#86C98A"
let mono = FontFamily.Parse("Cascadia Code, Consolas, Menlo, monospace")
