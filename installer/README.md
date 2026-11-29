# Installer & Distribution

System Guardian ships three distribution paths. All publish from the solution and
require the **Windows App SDK runtime** to be present on the target machine.

## 1. Inno Setup (recommended for a simple .exe installer)
- Install [Inno Setup 6](https://jrsoftware.org/isdl.php).
- Publish:
  ```powershell
  dotnet publish src/SystemGuardian.App -c Release -r win-x64 -o installer/publish/app
  dotnet publish src/SystemGuardian.PrivilegeBroker -c Release -r win-x64 -o installer/publish/broker
  dotnet publish src/SystemGuardian.Service -c Release -r win-x64 -o installer/publish/service
  ```
- Build: `iscc installer/SystemGuardian.iss`

## 2. WiX (MSI)
- Requires the WiX Toolset v3.
- `candle.exe installer/Product.wxs -out installer/Product.wixobj`
- `light.exe -ext WixUIExtension installer/Product.wixobj -out installer/SystemGuardian.msi`

## 3. MSIX (Microsoft Store / sideload)
- Use the Windows Application Packaging Project or `makeappx` with
  `installer/Package.appxmanifest`. Replace the `Publisher` identity with your
  code-signing certificate subject before packaging.

## Signing
Unsigned builds are **never** labeled as verified. Run `installer/sign.ps1` with an
owner-provided Authenticode certificate to produce signed binaries and an
`integrity.sha256` manifest. CI does not sign automatically because the
certificate/secret must not live in the repository.

## Uninstall
Inno/MSI register a clean uninstall that removes the app, the broker, the service,
and the scheduled task. Local reports under `%LOCALAPPDATA%\SystemGuardian` are
left in place unless the user chooses to remove them.
