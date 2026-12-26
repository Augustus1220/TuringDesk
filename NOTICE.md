# Upstream attribution

TuringDesk is an independent project and is not affiliated with TURZX.

The serial commands, USB wake sequence and frame encoding in
`src/TuringDesk.Protocol` are a C# adaptation of
[turing-smart-screen-python](https://github.com/mathoudebine/turing-smart-screen-python)
at commit [36ebc0a](https://github.com/mathoudebine/turing-smart-screen-python/tree/36ebc0a87729d7142bde2d3147e6fad5414bd75f).
The relevant upstream files are
[`lcd_comm_rev_c.py`](https://github.com/mathoudebine/turing-smart-screen-python/blob/36ebc0a87729d7142bde2d3147e6fad5414bd75f/library/lcd/lcd_comm_rev_c.py)
and [`serialize.py`](https://github.com/mathoudebine/turing-smart-screen-python/blob/36ebc0a87729d7142bde2d3147e6fad5414bd75f/library/lcd/serialize.py).

Original Rev C copyright notices:

- Copyright © 2021 Matthieu Houdebine (mathoudebine)
- Copyright © 2023 Alex W. Baulé (alexwbaule)
- Copyright © 2023 Arthur Ferrai (arthurferrai)

Changes made on 2026-12-07: ported the 5-inch device commands and frame packing
to C#, added Windows USB endpoint discovery, and bounded connection and I/O waits.

The adapted source is licensed under GPL-3.0-or-later. See [LICENSE](LICENSE).
`System.IO.Ports` is a separate Microsoft dependency distributed under the MIT license.

The FPS reader uses the standalone [Intel PresentMon 2.6.1](https://github.com/GameTechDev/PresentMon/releases/tag/v2.6.1)
console executable, distributed under the MIT license. The bundled x64 binary is
unchanged from the official release. Its SHA-256 is
`809c339627136cb618b1c702a330045614d90bed42a9a4c74f0d817d8142845a`.
See [third-party/PresentMon/LICENSE.txt](third-party/PresentMon/LICENSE.txt).
