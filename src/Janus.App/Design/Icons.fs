module Janus.App.Icons

open Avalonia
open Avalonia.Controls
open Avalonia.Controls.Documents
open Avalonia.Controls.Shapes
open Avalonia.FuncUI.Builder
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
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

let sortGlyph = PathGeometry.Parse("M4,2 L4,14 M1,5 L4,2 7,5 M12,14 L12,2 M9,11 L12,14 15,11")
let filtersGlyph = PathGeometry.Parse("M1,3 H15 M3,8 H13 M6,13 H10")
let groupsGlyph = PathGeometry.Parse("M2,2 H7 V7 H2 Z M10,2 H15 V7 H10 Z M2,10 H7 V15 H2 Z M10,10 H15 V15 H10 Z")
let propertiesGlyph = PathGeometry.Parse("M1,8 Q8,-2 15,8 Q8,18 1,8 Z M10,8 A2,2 0 1 1 6,8 A2,2 0 1 1 10,8")
let clockGlyph = PathGeometry.Parse("M14,8 A6,6 0 1 1 2,8 A6,6 0 1 1 14,8 Z M8,4 V8 L11,10")
let statusGlyph = PathGeometry.Parse("M1,8 H4 L6,3 9,13 11,8 H15")
let runningGlyph = PathGeometry.Parse("M8,2 A6,6 0 1 1 2.8,11 M9.5,8 A1.5,1.5 0 1 1 6.5,8 A1.5,1.5 0 1 1 9.5,8 Z")
let blockedGlyph = PathGeometry.Parse("M14,8 A6,6 0 1 1 2,8 A6,6 0 1 1 14,8 Z M4,12 L12,4")
let modeGlyph = PathGeometry.Parse("M2,5 H14 V13 H2 Z M8,2 V5 M5,8 V10 M11,8 V10")
let folderPlus = PathGeometry.Parse("M14,8 V13 H1 V3 H6 L8,5 H9 M12,2 V7 M9.5,4.5 H14.5")
let folderGlyph = PathGeometry.Parse("M1,4 H6 L8,6 H15 L13,13 H1 Z")
let turnsGlyph = PathGeometry.Parse("M2,2 H14 V11 H7 L3,14 V11 H2 Z")
let copyGlyph = PathGeometry.Parse("M5,5 H14 V14 H5 Z M2,10 V2 H10")
let forkGlyph = PathGeometry.Parse("M4,3 V14 M4,11 C4,7 12,8 12,3 M10,5 L12,3 14,5")
let customizationsGlyph = PathGeometry.Parse("M8,1.5 L9.8,6.2 L14.5,8 L9.8,9.8 L8,14.5 L6.2,9.8 L1.5,8 L6.2,6.2 Z")
let providerGlyph = PathGeometry.Parse("M2,4.5 C2,3.1 4.7,2 8,2 C11.3,2 14,3.1 14,4.5 C14,5.9 11.3,7 8,7 C4.7,7 2,5.9 2,4.5 Z M2,4.5 V11.5 C2,12.9 4.7,14 8,14 C11.3,14 14,12.9 14,11.5 V4.5 M2,8 C2,9.4 4.7,10.5 8,10.5 C11.3,10.5 14,9.4 14,8")
let modelGlyph = PathGeometry.Parse("M8,2 L14,5.5 L8,9 L2,5.5 Z M2,8.5 L8,12 L14,8.5 M2,11.5 L8,15 L14,11.5")
let composeGlyph = PathGeometry.Parse("M9,3 H3.5 C2.7,3 2,3.7 2,4.5 V12.5 C2,13.3 2.7,14 3.5,14 H11.5 C12.3,14 13,13.3 13,12.5 V7 M11.5,2.2 L13.8,4.5 L7.5,10.8 L5,11.2 L5.4,8.7 Z")
let folderOpenGlyph = PathGeometry.Parse("M1.5,4.5 H5.5 L7.2,6.2 H13.5 V7.5 M1.5,4.5 V12.5 H13 L14.8,7.8 H4.2 L2.5,12.5")

type IconPath() =
    inherit Path()
    do
        base.StrokeThickness <- 1.5
        base.StrokeLineCap <- PenLineCap.Round
        base.StrokeJoin <- PenLineJoin.Round
        base.Width <- 16.
        base.Height <- 16.
        base.VerticalAlignment <- VerticalAlignment.Center
        base.Bind(Shape.StrokeProperty, base.GetObservable(TextElement.ForegroundProperty)) |> ignore

let private inheritedIcon (data: Geometry) =
    ViewBuilder.Create<IconPath> [
        AttrBuilder<IconPath>.CreateProperty(Path.DataProperty, data, ValueNone)
    ]

let private fixedPath (data: Geometry) (brush: IBrush) =
    Path.create [
        Path.data data
        Path.stroke brush
        Path.strokeThickness 1.5
        Path.strokeLineCap PenLineCap.Round
        Path.strokeJoin PenLineJoin.Round
        Path.width 16.
        Path.height 16.
        Path.verticalAlignment VerticalAlignment.Center
    ]

let private scaled (size: float) (child: IView) =
    Viewbox.create [
        Viewbox.width size
        Viewbox.height size
        Viewbox.verticalAlignment VerticalAlignment.Center
        Viewbox.child child
    ]

let view data = inheritedIcon data
let viewSized size data = scaled size (inheritedIcon data)

let viewSemantic data brush = fixedPath data brush
let viewSemanticSized size data brush = scaled size (fixedPath data brush)

let native data =
    IconPath(Data = data)

let labelSized size geometry text =
    DockPanel.create [
        DockPanel.children [
            viewSized size geometry |> View.withAttrs [ DockPanel.dock Dock.Left; Control.margin (Thickness(0., 0., 6., 0.)) ]
            TextBlock.create [
                TextBlock.text text
                TextBlock.textTrimming TextTrimming.CharacterEllipsis
                TextBlock.verticalAlignment VerticalAlignment.Center
            ]
        ]
    ]

let label geometry text = labelSized 14. geometry text

let labelStatus geometry brush text =
    DockPanel.create [
        DockPanel.children [
            viewSemanticSized 14. geometry brush |> View.withAttrs [ DockPanel.dock Dock.Left; Control.margin (Thickness(0., 0., 6., 0.)) ]
            TextBlock.create [
                TextBlock.text text
                TextBlock.textTrimming TextTrimming.CharacterEllipsis
                TextBlock.verticalAlignment VerticalAlignment.Center
            ]
        ]
    ]

// Preserve the literal Content used by automation clients while rendering vector artwork.
let template geometry =
    Templates.FuncDataTemplate<obj>(fun _ _ ->
        Viewbox(Width = 16., Height = 16., Child = native geometry) :> (Control | null)) :> Templates.IDataTemplate

let trailing geometry text =
    DockPanel.create [
        DockPanel.children [
            viewSized 12. geometry |> View.withAttrs [ DockPanel.dock Dock.Right; Control.margin (Thickness(4., 0., 0., 0.)) ]
            TextBlock.create [
                TextBlock.text text
                TextBlock.textTrimming TextTrimming.CharacterEllipsis
                TextBlock.verticalAlignment VerticalAlignment.Center
            ]
        ]
    ]
