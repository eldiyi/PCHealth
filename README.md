# PCHealth

Herramienta para Windows que reúne en un solo programa la salud del hardware
(al estilo CrystalDiskInfo) y el análisis de espacio en disco (al estilo WinDirStat).

**Stack:** C# / .NET 10 (`net10.0-windows`). Solo lectura por defecto: nada se borra ni se cambia salvo que actives el modo de acciones, y siempre con vista previa y confirmación.

## Estructura

```
src/
  PCHealth.Core/   Lógica pura: modelos, recogida de datos (WMI, SMART…), escaneo, treemap
  PCHealth.Cli/    App de consola
  PCHealth.App/    App de escritorio (WPF, MVVM con CommunityToolkit.Mvvm)
  PCHealth.Service/ Servicio de Windows (medición diaria y datos de administrador)
installer/         Instalador MSI (WiX)
packaging/winget/  Plantillas de los manifiestos de winget
build/             publish.ps1 (portables + MSI, firma opcional) y winget.ps1
tests/
  PCHealth.Tests/  Tests xUnit (algoritmo del treemap, parseo SMART)
```

## Uso

```powershell
dotnet run --project src/PCHealth.App                    # aplicación gráfica
dotnet test                                              # tests
dotnet run --project src/PCHealth.Cli                    # inventario + salud SMART + diagnóstico
dotnet run --project src/PCHealth.Cli -- diagnostico     # solo el diagnóstico (añade --json para JSON)
dotnet run --project src/PCHealth.Cli -- navegadores     # apps con su propia copia de Chromium (añade --json)
dotnet run --project src/PCHealth.Cli -- espacio C:      # analizador de espacio
```

Para leer SMART de discos SATA e incluir carpetas protegidas, ejecuta la terminal como administrador.

### Publicar

```powershell
./build/publish.ps1 [-Version 1.2.3] [-Repository propietario/PCHealth]
```

Deja en `artifacts/` la app y la CLI portables (un solo `.exe` autocontenido cada una) y
`PCHealth-<versión>-x64.msi`, que instala app, CLI (en el PATH) y servicio en `%ProgramFiles%\PCHealth`.
Con `-Repository`, la app y `pchealth version` avisan de versiones nuevas publicadas en ese repositorio.
Al subir una etiqueta `vX.Y.Z`, GitHub Actions hace todo esto, firma si hay certificado
(secretos `SIGNING_CERT_BASE64` y `SIGNING_CERT_PASSWORD`), genera los manifiestos de winget y crea la versión.

## Hoja de ruta

- [x] **Fase 0** – Esqueleto de la solución y repositorio git
- [x] **Fase 1** – Inventario: CPU, RAM, GPU, discos físicos (tipo, bus, salud de Windows) y volúmenes
- [x] **Fase 2** – Salud SMART detallada (atributos, temperatura, horas, desgaste NVMe) y evaluación Bueno/Precaución/Malo
  - NVMe: log de salud vía `IOCTL_STORAGE_QUERY_PROPERTY` (funciona sin admin)
  - SATA: comando SMART vía ATA pass-through / `SMART_RCV_DRIVE_DATA` (**requiere administrador**)
- [x] **Fase 3** – Analizador de espacio: escaneo recursivo, tamaño por carpeta y por extensión
  - `pchealth espacio C: [--top N] [--profundidad N]` (Ctrl+C detiene y muestra lo escaneado)
  - Escaneo paralelo con `FileSystemEnumerable`; salta junctions/symlinks para no contar dos veces
  - Mejora futura: leer la MFT de NTFS directamente (como WizTree) para escanear en segundos
- [x] **Fase 4** – Interfaz gráfica (WPF): panel de salud + treemap
  - Pestaña *Salud*: resumen del equipo, tarjetas por disco, atributos SMART / log NVMe
  - Pestaña *Espacio*: árbol de carpetas, tipos de archivo y treemap squarified
  - Treemap: doble clic entra en la carpeta, clic derecho sube, clic selecciona
- [x] **Fase 5** – Correcciones y comprobaciones de hardware (XMP, canales de RAM, TRIM, enlace PCIe…)
  - Avisos (ahora en la pestaña *Diagnóstico*) y umbrales de temperatura por tipo de disco
  - Pendiente: usar los umbrales WCTEMP/CCTEMP que declara cada NVMe
- [x] **Fase 6** – Motor de diagnóstico y pestaña «Diagnóstico» con puntuación del equipo
  - `IHealthCheck` + `DiagnosticRunner` (en paralelo, con tiempo límite y errores aislados); puntuación 0-100
  - Comprobaciones: salud SMART, espacio libre, configuración del almacenamiento, enlace PCIe y memoria
- [x] **Fase 7** – Detector de Chromium/Electron incrustado (disco, RAM, versión, arranque)
  - Electron, CEF, Qt WebEngine y NW.js en Archivos de programa, AppData, Steam, Epic y juegos de la Store
  - Versión de Chromium y antigüedad estimada, procesos y RAM, arranque con Windows y alternativas web
  - Pestaña «Navegadores escondidos» y comprobación en el diagnóstico; las versiones se cachean en `%LOCALAPPDATA%\PCHealth`
- [x] **Fase 8** – Rendimiento oculto: arranque, runtimes duplicados, WHEA/BSOD, batería…
  - Pantallazos azules (código explicado y minivolcado) y apagados bruscos; errores WHEA por componente
  - Tiempo de arranque y culpables (administrador), programas al iniciar sesión y tareas programadas frecuentes
  - Aplicaciones que fallan, runtimes sin soporte o repetidos, desgaste de batería, controlador de la gráfica
  - Opciones de Windows (plan de energía, integridad de memoria, Modo juego, HAGS) solo como información
- [x] **Fase 9** – Espacio avanzado: basura conocida, antigüedad, duplicados, lectura de la MFT
  - Catálogo de 28 ubicaciones (temporales, cachés de shaders, navegadores, npm/pip/NuGet…, Windows.old, discos de WSL/Docker) con nivel de seguridad; `pchealth basura`
  - Lista plana de archivos filtrada por tamaño y antigüedad; duplicados por tamaño → hash de extremos → xxHash completo, sin contar enlaces duros
  - Lectura directa de la MFT en NTFS cuando se ejecuta como administrador (`pchealth espacio C:\ --comparar`), con vuelta al recorrido normal
- [x] **Fase 10** – Interfaz: modo oscuro/Mica, panel general, treemap y exportar informe
  - Tema claro y oscuro que sigue al de Windows en vivo (o `--tema claro|oscuro`), Fluent con Mica y Segoe Fluent Icons
  - Pestaña Resumen: puntuación, 5 tarjetas de estado y «Las 3 cosas que deberías hacer»; informe en HTML o Markdown y «Copiar resumen», con opción de ocultar números de serie
  - Treemap con nombres, leyenda, menú contextual, ruta clicable, Retroceso para subir y zoom animado; iconos del sistema en el árbol y % del análisis
  - Salud: anillo de vida, explicación de cada atributo SMART, valor bruto en hexadecimal y filtro «solo importantes»
- [x] **Fase 11** – Sensores de temperatura y ventiladores (LibreHardwareMonitor)
  - Pestaña Sensores con gráficas en vivo de los últimos 5 minutos (temperatura y carga de CPU y GPU) y tabla de todos los sensores con mínimo y máximo; `pchealth sensores`
  - Avisos de temperatura alta, de limitación térmica (distancia a TjMax o caída de frecuencia con carga y calor) y de ventilador parado con la CPU caliente
  - Controlador: PawnIO (firmado, se instala aparte); PCHealth no instala ni usa WinRing0. Sin él se ocultan los valores de CPU que serían inventados y la interfaz explica qué falta
- [x] **Fase 12** – Historial en SQLite, tendencias y alertas
  - Una medición al día en `%LOCALAPPDATA%\PCHealth\history.db` (puntuación, ocupación de cada unidad, valores SMART clave por número de serie, hallazgos y tiempo de arranque si hay permisos); se guarda al analizar en la app o con `pchealth diagnostico`
  - Tendencias de los últimos 30 días: unidades que se llenarán (regresión lineal), contadores SMART que suben, desgaste de SSD NVMe, caídas de la puntuación y arranques más lentos
  - Gráfica de la puntuación y tendencias en Resumen; evolución de cada volumen en Salud; `pchealth historial`
  - Icono en la bandeja del sistema y notificación de Windows con cada tendencia nueva (mientras la app está abierta)
- [x] **Fase 13** – Servicio en segundo plano
  - Proyecto `PCHealth.Service` (servicio de Windows como `LocalSystem`): una medición al día en `%ProgramData%\PCHealth\history.db` (volúmenes, SMART y último arranque) aunque no se abra la app; la carpeta solo la pueden escribir el sistema y los administradores
  - Tubería con nombre `PCHealth.Service` (solo sistema, administradores y usuarios con sesión en el equipo; nada por red), con órdenes de solo lectura: `status`, `smart` y `boot`. El cliente comprueba que el servidor esté en la sesión 0, para que ningún programa normal pueda hacerse pasar por el servicio
  - Sin ser administrador, la app y la CLI piden al servicio el SMART de los discos SATA y el registro de arranques; el historial del usuario se junta con el del servicio día a día. Sin servicio todo sigue funcionando como antes
  - `pchealth servicio estado|instalar|desinstalar [--ruta CARPETA]`: instalar (desde una consola de administrador) copia el servicio a `%ProgramFiles%\PCHealth\Servicio` y lo registra con arranque automático retrasado
  - Para probarlo sin instalar: ejecutar `PCHealth.Service.exe` como programa normal con `PCHEALTH_PIPE` y `PCHEALTH_SERVICE_DB`
- [x] **Fase 14** – Modo de acciones opcional y distribución
  - Modo de acciones (desactivado por defecto, casilla arriba a la derecha): enviar a la Papelera desde el mapa, vaciar cachés seguras de «Basura conocida», borrar `node_modules`, quitar o volver a poner una app en el inicio (vía `StartupApproved`, reversible) y abrir su desinstalador
  - Cada acción enseña antes la lista, el tamaño y cómo deshacerla, y queda anotada en `%LOCALAPPDATA%\PCHealthcciones.log` (`pchealth acciones`). Al borrar no se siguen enlaces y se rechazan rutas generales
  - Versión común en `Directory.Build.props`; `build/publish.ps1` genera portables de un solo archivo y el MSI (WiX), que registra el servicio con arranque retrasado y reinicio si falla. Si el servicio está instalado a mano, el MSI pide desinstalarlo antes
  - Avisos de versión nueva consultando las versiones de GitHub (`pchealth version`); se puede desactivar con `"checkForUpdates": false` en `%LOCALAPPDATA%\PCHealthjustes.json`
  - Manifiestos de winget, firma opcional y GitHub Actions: compilación y tests en cada push y publicación en cada etiqueta

Detalle de cada fase en [docs/PLAN.md](docs/PLAN.md).
