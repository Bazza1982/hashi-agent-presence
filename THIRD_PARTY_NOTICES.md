# Third-party software notices

HASHI Agent Presence’s original software is under [MIT](LICENSE). The dependencies below keep their own terms and notices. See [asset licences](ASSET_LICENSES.md) for character media.

| Component | Use in this project | Upstream terms and notices |
| --- | --- | --- |
| Microsoft .NET and Windows Desktop (.NET 10) | Build framework and runtime. The Windows self-contained build includes runtime components. | [Microsoft .NET distribution terms](https://dotnet.microsoft.com/en-us/dotnet/distribution) and the licence and third-party notices shipped with the runtime used for the build. The [dotnet/runtime licence](https://github.com/dotnet/runtime/blob/main/LICENSE.TXT) covers the upstream runtime source. |
| Microsoft Edge WebView2 SDK 1.0.4258.31 and WebView2 Runtime | The SDK is a NuGet dependency. The runtime must be available on the Windows host. | [SDK package and licence](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4258.31) and [Microsoft’s WebView2 distribution documentation](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution). Follow the applicable Microsoft terms for any runtime installer or files distributed with a build. |
| NAudio 2.2.1 | NuGet dependency for Windows audio. | [Package and licence](https://www.nuget.org/packages/NAudio/2.2.1) and [upstream MIT licence](https://github.com/naudio/NAudio/blob/master/license.txt). |

For a binary distribution, retain the notices and licence texts required by the exact resolved SDK, runtime, and packages, including applicable transitive components. Check the assembled distribution to confirm they are present. This inventory describes the direct dependencies in the source project.
