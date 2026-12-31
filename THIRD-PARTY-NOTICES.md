# Third-party notices

PiTools is under the [MIT license](LICENSE). It contains or uses the parts below, which keep their own licenses.

| Part | Copyright | License |
|---|---|---|
| Bootstrap 5.3.3 | 2011-2024 The Bootstrap Authors | [MIT](https://github.com/twbs/bootstrap/blob/v5.3.3/LICENSE) |
| Markdig 0.42.0 | 2018-2019 Alexandre Mutel | [BSD-2-Clause](https://github.com/xoofx/markdig/blob/0.42.0/license.txt) |
| .NET 10 runtime, ASP.NET Core and Microsoft.Extensions | .NET Foundation and Contributors, Microsoft Corporation | [MIT](https://github.com/dotnet/runtime/blob/main/LICENSE.TXT) |
| dotnet-install.sh, in `Scripts` | .NET Foundation and contributors | [MIT](https://github.com/dotnet/install-scripts/blob/main/LICENSE.txt) |

The full texts are in [Packaging/licenses](Packaging/licenses). The package installs them, together with those of .NET and the parts that .NET itself contains, in `/usr/share/doc/pitools`.

Programs that PiTools installs or uses on the Pi, such as Docker, Tailscale, rclone, FreeRADIUS and Claude Code, aren't part of it. They come from their makers under their own terms.
