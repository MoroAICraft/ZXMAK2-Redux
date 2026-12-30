# Pixel-aware scaling

The WinForms renderer uses one D3D9 pass over the existing texture. Every destination pixel is integrated over its footprint in source coordinates. Each axis is split into 1, 2 or 4 equal subintervals depending on scale. The full footprint is covered down to a quarter of the input dimensions. Smaller previews cap the cost at 16 bilinear taps. The integer fast path uses point sampling. If 1:1 would crop the picture in either integer mode, the picture fits the window without changing the saved scale mode. The Stretch mode still stretches.

The default is off. Enable or disable the feature in View. Disabling restores legacy geometry and the previous Antialias setting. The menu shows the active mode on opening. Integer and GPU indicate normal operation. Lite indicates the lightweight fallback and its reason. The watchdog uses elapsed time between host presentations only. A persistent delay can trigger the lighter mode regardless of the underlying cause. Toggle the option off and on to retry after a slowdown. Device recreation also retries the hardware path.

## Test

From the source root, call the following in PowerShell with a fresh extracted Clean folder and a new output directory.

    .\tools\TsConf191\Check.ps1 -Runtime C:\Test\Clean -Output C:\Test\PixelProbe

The test creates a separate copy. It compares colour values on a real Direct3D 9 test surface to an independent CPU calculation of coverage on a synthetic pattern. This requires a hardware D3D9 device supporting pixel shader 3.0. It also checks menu persistence, the software fallback, integer modes, view changes and recovery from simulated slow presentations. Only the test reads pixels back and waits for completion. Timings are for the synthetic upload, draw and readback fence without vertical sync.

## Shader source

The bytecode in PixelScaling.cs is generated from PixelScaling.hlsl by the standard Windows D3D compiler. To verify it with the same compiler version run the following from the source root.

    python tools/TsConf191/compile.py --check

To regenerate after editing HLSL run the command without the --check flag. No shader compiler or Python installation is needed for normal builds or to play.
