# Third-party notices

This module bundles or links the following third-party work. Rook's own code in this module is
MPL-2.0; the notices below cover the third-party parts only.

## Mint

- Project: `trumank/mint`
- License: MIT
- Copyright: 2023 Truman Kilen
- Full text: [`THIRD-PARTY-MINT.txt`](THIRD-PARTY-MINT.txt)
- Used for the cooked integration assets under
  `src/Re.Eco.Drg/Integration/integration.zip` (`MI_SpawnMods`, `BPL_MINT`, JSON library and UI
  widgets), the proxy hook in `src/Re.Eco.Drg/MintHook/x3daudio1_7.dll`, and as the reference for
  the asset patches and `meta` postcard schema.
- Hook source commit: `57aa964e7789f132481813a8f4b5781f924eccd1`.
- Hook built with:
  `cargo xwin build -p hook --release --target x86_64-pc-windows-msvc`.
- Bundled hook SHA-256:
  `796deb2fdd4d5c2acad1fb6f16721817a5dc6feb388626e2200aae666104be7d`.
- The hook is loaded by the Windows game under Proton; it is not a Linux shared library.

## UAssetAPI

- Project: https://github.com/atenfyr/UAssetAPI
- Package: `UAssetAPI` 1.1.0
- License: MIT
- Copyright: 2020-2026 atenfyr
- Used to read and write the cooked UE4.27 assets and, through its embedded `repak_bind` native
  library, to read and write the game and mod paks.

## CityHash.Net

- Project: https://github.com/knuppe/cityhash
- Package: `CityHash.Net` 1.0.1
- License: MIT (as declared by the package metadata)
- Copyright: Gustavo Knuppe and the original CityHash authors
- Used only for the CityHash64 values in `FSD/AssetRegistry.bin`.

## MIT license text

The MIT license text below applies to UAssetAPI and CityHash.Net; Mint's copy is in
`THIRD-PARTY-MINT.txt`.

```text
MIT License

Copyright (c) 2020 - 2026 atenfyr
Copyright (c) Gustavo Knuppe and the original CityHash authors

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
