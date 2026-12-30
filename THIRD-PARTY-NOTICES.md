# Third-party notices

PiTools is under the [MIT license](LICENSE). It contains or uses the parts below, which keep their own licenses.

| Part | Copyright | License |
|---|---|---|
| Bootstrap 5.3.3 | 2011-2024 The Bootstrap Authors | [MIT](https://github.com/twbs/bootstrap/blob/v5.3.3/LICENSE) |
| .NET 10 runtime, ASP.NET Core and Microsoft.Extensions | .NET Foundation and Contributors, Microsoft Corporation | [MIT](https://github.com/dotnet/runtime/blob/main/LICENSE.TXT) |
| dotnet-install.sh, in `Scripts` | .NET Foundation and contributors | [MIT](https://github.com/dotnet/install-scripts/blob/main/LICENSE.txt) |
| MongoDB.Driver and MongoDB.Bson 3.14.2 | 2010-present MongoDB Inc. | [Apache 2.0](https://www.apache.org/licenses/LICENSE-2.0) |
| DnsClient 1.6.1 | 2021 Michael Conrad | [Apache 2.0](https://www.apache.org/licenses/LICENSE-2.0) |
| SharpCompress 0.48.1 | 2025 Adam Hathcock | [MIT](https://licenses.nuget.org/MIT) |
| ZstdSharp.Port 0.7.3 | 2023 Oleg Stepanischev | [MIT](https://licenses.nuget.org/MIT) |
| Snappier 1.3.1 | 2011-2020 Google, Inc. and Snappier Authors | [BSD 3-Clause](https://licenses.nuget.org/BSD-3-Clause) |

The full texts are in [Packaging/licenses](Packaging/licenses). The package installs them, together with those of .NET and the parts that .NET itself contains, in `/usr/share/doc/dotnet-linux-utils`.

Programs that PiTools installs or uses on the Pi, such as Docker, Tailscale, rclone, FreeRADIUS and Claude Code, aren't part of it. They come from their makers under their own terms.
