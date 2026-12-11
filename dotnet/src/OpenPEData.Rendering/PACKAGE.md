# OpenPEData.Rendering

Draws the screens (WinCC Unified, WinCC Classic) and faceplate types of a TIA Portal project read with
[OpenPEData](https://www.nuget.org/packages/OpenPEData) as PNG or SVG, without TIA Portal. Windows only (WPF).

```csharp
using OpenPEData;
using OpenPEData.Rendering;

using var project = TiaProject.Open(@"C:\Projects\Plant.zap21");
var renderer = new ProjectRenderer(project);
foreach (var s in renderer.Screens())
    renderer.RenderScreen(s.Hmi, s.Screen).Save($"{s.Hmi}_{s.Screen}.png");
renderer.RenderFaceplate("FP_Motor", options: new ImageOptions { Format = ImageFormat.Svg, Scale = 2 }).Save("FP_Motor.svg");
```

- `RenderScreen(hmi, screen, options)` and `RenderFaceplate(type, version, options)` return the image, its size in
  pixels and `NotRendered`, the items drawn as a placeholder.
- `ImageOptions`: `Format` (Png, Svg), `Scale`, `Language`, `RuntimeVisibility` (leave out items with Visible false),
  `InScreenWindow` (draw a screen inside the screen window it is loaded into).
- SVG: the drawing is embedded in the SVG document as a PNG image.
- The drawing is the one of the OpenPEData viewer. Values come from the project, not from a runtime.

Mozilla Public License 2.0. Not affiliated with Siemens AG. SIMATIC, STEP 7, TIA Portal and WinCC are trademarks of
Siemens AG. Provided without warranty.
