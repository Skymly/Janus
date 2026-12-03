module Janus.App.Icons

open Avalonia
open Avalonia.Controls
open Avalonia.Controls.Shapes
open Avalonia.FuncUI.DSL
open Avalonia.Layout
open Avalonia.Media

let search = PathGeometry.Parse("M11,7 A4,4 0 1 1 3,7 A4,4 0 0 1 11,7 M10,10 L14,14")
let more = PathGeometry.Parse("M2,8 h1 M7.5,8 h1 M13,8 h1")
let rail = PathGeometry.Parse("M2,2 H14 V14 H2 Z M6,2 V14")
let pane = PathGeometry.Parse("M2,2 H14 V14 H2 Z M10,2 V14")
let sun = PathGeometry.Parse("M11,8 A3,3 0 1 1 5,8 A3,3 0 0 1 11,8 M8,1 V3 M8,13 V15 M1,8 H3 M13,8 H15 M3,3 L4.5,4.5 M11.5,11.5 L13,13 M3,13 L4.5,11.5 M11.5,4.5 L13,3")
let moon = PathGeometry.Parse("M12.8,10.3 A6,6 0 0 1 6,2 A6,6 0 1 0 13,10 Z")
let settings = PathGeometry.Parse("M2,4 H7 M10,4 H14 M2,12 H5 M8,12 H14 M7,2 V6 H10 V2 Z M5,10 V14 H8 V10 Z")
let terminal = PathGeometry.Parse("M1,2 H15 V14 H1 Z M4,6 L7,8 4,10 M9,11 H12")
let globe = PathGeometry.Parse("M15,8 A7,7 0 1 1 1,8 A7,7 0 1 1 15,8 Z M1,8 H15 M8,1 C4,4 4,12 8,15 C12,12 12,4 8,1")
let file = PathGeometry.Parse("M3,1 H9 L13,5 V15 H3 Z M9,1 V5 H13")
let plan = PathGeometry.Parse("M2,4 L3.5,5.5 6,2 M8,4 H14 M2,9 L3.5,10.5 6,7 M8,9 H14 M8,13 H13")
let keyboard = PathGeometry.Parse("M1,3 H15 V13 H1 Z M4,6 H5 M7,6 H8 M10,6 H11 M5,10 H11")
let bolt = PathGeometry.Parse("M9,1 L3,9 H7 L6,15 13,7 H9 Z")
let back = PathGeometry.Parse("M10,3 L5,8 10,13")
let forward = PathGeometry.Parse("M6,3 L11,8 6,13")
let chevronDown = PathGeometry.Parse("M4,6 L8,10 12,6")
let up = PathGeometry.Parse("M3,9 L8,4 13,9 M8,4 V14")
let down = PathGeometry.Parse("M3,7 L8,12 13,7 M8,12 V2")
let refresh = PathGeometry.Parse("M13,6 A5.5,5.5 0 1 0 13,10 M13,2 V6 H9")
let close = PathGeometry.Parse("M3,3 L13,13 M13,3 L3,13")
let check = PathGeometry.Parse("M2,8 L6,12 14,4")
let plus = PathGeometry.Parse("M8,2 V14 M2,8 H14")
let changes = PathGeometry.Parse("M3,1 H13 V15 H3 Z M5,6 H11 M8,3 V9 M5,12 H11")
let stop = PathGeometry.Parse("M3,3 H13 V13 H3 Z")
let ring = PathGeometry.Parse("M13,8 A5,5 0 1 1 3,8 A5,5 0 0 1 13,8 Z")

let private path thickness (data: Geometry) (brush: IBrush) =
    Path.create [
        Path.data data
        Path.stroke brush
        Path.strokeThickness thickness
        Path.strokeLineCap PenLineCap.Round
        Path.strokeJoin PenLineJoin.Round
        Path.width 16.
        Path.height 16.
        Path.verticalAlignment VerticalAlignment.Center
    ]

let view data brush = path 1.5 data brush

// Scale the entire 16-unit canvas so short strokes (especially the chevron) retain their proportions.
let private scaledStroke size = (if size >= 15. then 1.45 else 1.4) * 16. / size

let viewSized size data brush =
    Viewbox.create [
        Viewbox.width size
        Viewbox.height size
        Viewbox.verticalAlignment VerticalAlignment.Center
        Viewbox.child (path (scaledStroke size) data brush)
    ]

let native data =
    Path(Data = data, Stroke = (Theme.current ()).TextSecondary, StrokeThickness = 1.5,
         StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, Width = 16., Height = 16.)

let labelSized size geometry brush text =
    DockPanel.create [
        DockPanel.children [
            viewSized size geometry brush |> View.withAttrs [ DockPanel.dock Dock.Left; Control.margin (Thickness(0., 0., 6., 0.)) ]
            TextBlock.create [
                TextBlock.text text
                TextBlock.textTrimming TextTrimming.CharacterEllipsis
                TextBlock.verticalAlignment VerticalAlignment.Center
            ]
        ]
    ]

let label geometry brush text = labelSized 13. geometry brush text

// Preserve the literal Content used by automation clients while rendering vector artwork.
let template geometry =
    Templates.FuncDataTemplate<obj>(fun _ _ ->
        let icon = native geometry
        icon.StrokeThickness <- scaledStroke 15.
        Viewbox(Width = 15., Height = 15., Child = icon) :> (Control | null)) :> Templates.IDataTemplate

let trailing geometry brush text =
    DockPanel.create [
        DockPanel.children [
            viewSized 12. geometry brush |> View.withAttrs [ DockPanel.dock Dock.Right; Control.margin (Thickness(4., 0., 0., 0.)) ]
            TextBlock.create [
                TextBlock.text text
                TextBlock.foreground brush
                TextBlock.textTrimming TextTrimming.CharacterEllipsis
                TextBlock.verticalAlignment VerticalAlignment.Center
            ]
        ]
    ]
