# Third-party notices

## Upstream reference

[hloolx/codex-proxy-switcher-win](https://github.com/hloolx/codex-proxy-switcher-win/tree/2c0999c) at commit `2c0999c` is the compatibility reference for the legacy settings location.
Copyright (c) 2026 hloolx. See [MIT license](licenses/codex-proxy-switcher-win.MIT.txt).
The importer previews legacy profiles and omits embedded credentials. It does not write to the upstream configuration.

## Runtime and UI

The self-contained win-x64 distribution includes both .NET 10 runtime packs. The following files ship in the portable ZIP under `licenses/dotnet/`.

- .NET Runtime (`Microsoft.NETCore.App.Runtime.win-x64`) ships under the MIT license. See `dotnet-runtime.LICENSE.txt` and the bundled third-party notices in `dotnet-runtime.THIRD-PARTY-NOTICES.txt`.
- .NET Windows Desktop Runtime (`Microsoft.WindowsDesktop.App.Runtime.win-x64`) ships under the MIT license. See `windowsdesktop-runtime.LICENSE.txt`.

### Other UI components

- Microsoft.Web.WebView2 supplies the WPF control and native loader. See the [SDK license](licenses/webview2.LICENSE.txt) and [notices](licenses/webview2.NOTICE.txt). The Evergreen runtime is separately installed.
- React, React DOM and scheduler use the [Meta MIT license](licenses/react.MIT.txt).
- Tailwind CSS uses the [Tailwind Labs MIT license](licenses/tailwindcss.MIT.txt).
- Lucide React includes Feather-derived icons. See the [ISC and MIT notices](licenses/lucide-react.txt).

## Build and test dependencies

.NET SDK, Windows SDK targeting packs, Microsoft.NET.Test.Sdk, xUnit, Vite, TypeScript and the Vite plugins are development dependencies. See `Directory.Packages.props` and `web/pnpm-lock.yaml` for resolved inputs. Retain these notices and the accompanying licenses when distributing the desktop output.
