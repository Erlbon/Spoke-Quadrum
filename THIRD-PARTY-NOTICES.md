# Third-party notices

`Spoke-Quadrum` (`Quadrum.exe`, `quadrum_media.dll` and `ironrdpax.dll`) carries code from the projects below under their respective licenses.

## OpenUU (`openuu_win_media.cpp`, `openuu_win_media.h`, `VideoDisplayRenderer`)

Source: https://github.com/onekb/OpenUU

```text
MIT License

Copyright (c) 2026 onekb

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
```

## Jost, Atkinson Hyperlegible Next, Atkinson Hyperlegible Mono (SIL Open Font License 1.1)

Roda's typefaces, in `Roda-Look/Fonts` (the submodule Roda-Look) and built into the program. Their licences' full texts are the
`*-OFL.txt` files there and in the `Fonts` folder beside the program. The fonts are not changed and are not sold on their own.

- Jost: https://github.com/indestructible-type/Jost, version 3.710 (Light, Regular, Medium, SemiBold, Bold, Italic). Copyright 2020
  The Jost Project Authors.
- Atkinson Hyperlegible Next: https://github.com/googlefonts/atkinson-hyperlegible-next, version 2.001 (Regular, Medium, SemiBold,
  Bold, Italic), made by the Braille Institute of America. Copyright 2020-2024 The Atkinson Hyperlegible Next Project Authors.
- Atkinson Hyperlegible Mono: https://github.com/googlefonts/atkinson-hyperlegible-next-mono (Regular, Bold, Italic, Bold Italic),
  made by the Braille Institute of America. Copyright 2020-2024 The Atkinson Hyperlegible Mono Project Authors.

---

## MarcusW.VncClient

Source: https://github.com/MarcusWichelmann/MarcusW.VncClient

```text
MIT License

Copyright (c) Marcus Wichelmann and contributors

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
```

## IronRDP (`ironrdpax.dll`)

Source: https://github.com/Devolutions/IronRDP, MIT or Apache-2.0, copyright Devolutions Inc. and contributors.

`native/build-ironrdp.ps1` builds the control from that source, with the change in `native/ironrdp-easy-print.patch`. The
licence texts of IronRDP and of every package in it are in `IRONRDP-THIRD-PARTY-NOTICES.txt`, beside the program.

## Devolutions.MsRdpEx

Source: https://github.com/Devolutions/MsRdpEx

```text
MIT License

Copyright (c) Devolutions Inc.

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
```

## .NET Runtime

Source: https://github.com/dotnet/runtime and https://github.com/dotnet/wpf. The release includes the .NET and Windows Desktop
runtimes; `DOTNET-THIRD-PARTY-NOTICES.txt` next to this file lists what they carry in turn.

```text
The MIT License (MIT)

Copyright (c) .NET Foundation and Contributors

All rights reserved.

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
```

## RDPilot (`FullscreenKeyboardHook.cs` low-level keyboard hook pattern)

Source: https://github.com/ErnieBernie10/RDPilot (`RDPilot.Client/Services/WindowsKeyboardGrab.cs`).

```text
MIT License

Copyright (c) 2026 RDPilot contributors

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
```


## RoyalTerminal (MIT) — managed VT & ConPTY slice (`src/Roda.TerminalCore/Upstream`)

Source: https://github.com/royalapplications/RoyalTerminal, commit `c6e37fa` (v0.7.1), pure-managed VT and PTY slice
(`RoyalTerminal.Terminal`, `RoyalTerminal.Terminal.Vt.Managed`, `RoyalTerminal.Terminal.Vt.Default`,
`RoyalTerminal.Unicode`, `RoyalTerminal.Sixel`, `RoyalTerminal.Terminal.Pty.Windows`, `RoyalTerminal.Terminal.Pty.Unix`,
`RoyalTerminal.Terminal.Pty.Platform`, and `RoyalTerminal.Terminal.Transport.Pty`; none of RoyalTerminal's native
`libghostty-vt`, Avalonia, SkiaSharp, HarfBuzz, or `SSH.NET` dependencies are used).

This slice also carries upstream algorithms and data noted in `src/Roda.TerminalCore/Upstream/THIRD-PARTY-NOTICES.txt`:
- **Ghostty** (https://github.com/ghostty-org/ghostty, MIT, Copyright (c) 2024 Mitchell Hashimoto, Ghostty contributors)
  and **Zig 0.16.0** (https://github.com/ziglang/zig, MIT, Copyright (c) Zig contributors) — snapshot storage/hash/CRC32C
  algorithms and X11 color data.
- **Avalonia** (https://github.com/AvaloniaUI/Avalonia, MIT) — Unicode data accessor adaptation in `UnicodeData.cs`.
- **Unicode Character Database 18.0.0** (https://www.unicode.org/license.txt, Unicode License v3, Copyright © 2026
  Unicode, Inc.) — in `Unicode18Data.Generated.cs`.

```text
MIT License

Copyright (c) 2026 Royal Apps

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
```
