# Third-party notices

`LiquidGlass.WinUI3` declares the dependencies listed below. Their binaries are
resolved from their own NuGet packages and remain governed by their respective
license terms.

## Microsoft dependencies

- `Microsoft.Graphics.Win2D` 1.4.0
- `Microsoft.WindowsAppSDK` 2.3.1

The Win2D package links its applicable license terms from its NuGet metadata.
The Windows App SDK package distributes its own `license.txt` and `NOTICE.txt`.
Those terms are separate from the MIT License for `LiquidGlass.WinUI3`.

## Vortice.Windows dependencies

- `Vortice.Direct3D11` 3.8.3
- `Vortice.D3DCompiler` 3.8.3
- `Vortice.DXGI` 3.8.3
- `Vortice.WinUI` 3.8.3

The resolved transitive graphics packages include `Vortice.DirectX`,
`Vortice.Mathematics`, `SharpGen.Runtime`, and `SharpGen.Runtime.COM`. The exact
resolved dependency graph is recorded in
`src/LiquidGlass.WinUI3/packages.lock.json`.

Vortice.Windows is licensed under the MIT License:

Copyright (c) Amer Koleci and contributors.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
