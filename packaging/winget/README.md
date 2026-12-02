# Manifiestos de winget

Plantillas para publicar PCHealth en [winget-pkgs](https://github.com/microsoft/winget-pkgs).
`build/winget.ps1` las rellena (versión, hash y ProductCode del MSI) y deja el resultado en
`artifacts/winget/<versión>/`; el flujo de publicación de GitHub lo hace en cada etiqueta `vX.Y.Z`.

Para enviarlas: `winget validate artifacts/winget/<versión>` y después
`wingetcreate submit artifacts/winget/<versión>` (o un PR a mano a winget-pkgs en
`manifests/<inicial>/<Propietario>/PCHealth/<versión>/`).
