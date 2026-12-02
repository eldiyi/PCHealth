# Plan de desarrollo de PCHealth (fases 5 a 14)

Continúa la hoja de ruta del README a partir de la fase 4. Las antiguas fases 5 (sensores)
y 6 (historial) quedan integradas aquí.

## Principios que se mantienen

- **Solo lectura por defecto.** Las fases 5 a 13 solo leen. Las acciones que cambian el
  equipo (fase 14) van en un modo aparte, con confirmación, y borrando siempre a la Papelera.
- **La lógica, en `PCHealth.Core`**, sin WPF, con tests xUnit. La App y la CLI solo muestran.
- **Funcionar sin administrador.** Lo que necesite permisos lo indica en lugar de fallar.
- **Cada fase se puede publicar por separado** y deja la aplicación en un estado útil.

## Orden y dependencias

```
5 Correcciones ──┐
                 ├─> 6 Motor de diagnóstico ─┬─> 7 Detector Chromium/Electron
                 │                           ├─> 8 Rendimiento oculto
                 │                           └─> 9 Espacio avanzado
10 Interfaz (tema y panel general) ──────────┘   (el panel general se alimenta de la fase 6)
11 Sensores ─> 12 Historial y alertas ─> 13 Servicio en segundo plano ─> 14 Acciones · Distribución
```

La fase 10 se puede hacer en paralelo con las 7 a 9, porque toca sobre todo XAML.

---

## Fase 5 – Correcciones y comprobaciones de hardware

Son mejoras rápidas sobre datos que ya se leen o casi.

| Tarea | Detalle técnico | Dónde |
|---|---|---|
| Comprobación de XMP/EXPO | Guardar por separado `Speed` (nominal) y `ConfiguredClockSpeed` (real) en `MemoryModuleInfo`. Avisar si la real es menor que la nominal. | `HardwareModels.cs`, `InventoryCollector.GetMemory` |
| RAM en un solo canal | Deducirlo de `DeviceLocator`/`BankLabel` (`ChannelA-DIMM0`…) y del número de módulos. Si no se puede saber, no se avisa. | `InventoryCollector` |
| Umbrales de temperatura por tipo de disco | Clase `TemperatureThresholds` (HDD, SSD SATA y NVMe) que usen a la vez `HealthEvaluator` y `Palette.ForTemperature`. NVMe: usar los umbrales WCTEMP/CCTEMP del propio disco si los da. | `Core/Smart`, `App/Theme/Palette.cs` |
| Memoria de la GPU real | Leer `HardwareInformation.qwMemorySize` en `HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-…}\000N`. Si no está, usar `AdapterRAM`. | `InventoryCollector.GetGpus` |
| TRIM activado | `HKLM\SYSTEM\CurrentControlSet\Control\FileSystem\DisableDeleteNotification`. | nuevo `StorageChecks` |
| Velocidad del enlace PCIe del NVMe | SetupAPI: `DEVPKEY_PciDevice_CurrentLinkSpeed/Width` frente a `MaxLinkSpeed/Width` del dispositivo PCI padre. | nuevo `PciLinkReader` (P/Invoke) |
| Modo SATA AHCI | Servicio del controlador de almacenamiento (`storahci`, `iaStorAC`/`iaStorV`…). | `StorageChecks` |
| Windows instalado en un HDD | Volumen del sistema ↔ disco físico ↔ `MediaType`. | `StorageChecks` |
| Alineación de particiones | `Win32_DiskPartition.StartingOffset % 4096 != 0`. | `StorageChecks` |

**Tests:** parseo de `DeviceLocator`, umbrales por tipo y cálculo de alineación.
**Terminada cuando:** la pestaña Salud y la CLI muestran estos avisos (antes de la fase 6, como texto en las razones o en el inventario).

---

## Fase 6 – Motor de diagnóstico y pestaña «Diagnóstico»

Es la base de las fases 7, 8 y 9: todas generan *hallazgos* con el mismo formato.

**Core** (`PCHealth.Core/Diagnostics/`):
```csharp
public enum Severity { Info, Suggestion, Warning, Critical }
public sealed record Finding(
    string CheckId, Severity Severity, string Title, string WhyItMatters,
    string? HowToFix, Impact? Impact, IReadOnlyList<string> Evidence);
public sealed record Impact(ulong? DiskBytes, ulong? RamBytes, TimeSpan? BootTime);

public interface IHealthCheck
{
    string Id { get; }
    string Category { get; }           // Hardware, Almacenamiento, Arranque, Apps…
    bool RequiresAdmin { get; }
    Task<IReadOnlyList<Finding>> RunAsync(DiagnosticContext ctx, CancellationToken ct);
}
```
- `DiagnosticContext` comparte el inventario y los datos SMART ya leídos, para no repetir consultas WMI.
- `DiagnosticRunner` ejecuta las comprobaciones en paralelo, con tiempo límite por comprobación, y captura sus errores (una comprobación que falla no tumba las demás).
- Las comprobaciones de la fase 5 se convierten en `IHealthCheck`.
- **Puntuación del equipo (0-100):** se resta por gravedad, con un máximo por categoría para que una sola categoría no la hunda entera.

**App:** pestaña «Diagnóstico» con los hallazgos agrupados por categoría, ordenados por gravedad, con el ahorro estimado y un desplegable para «Por qué importa / Cómo arreglarlo».
**CLI:** `pchealth diagnostico [--json]`.
**Tests:** el runner con comprobaciones falsas (tiempo límite, excepción, cancelación) y la puntuación.

---

## Fase 7 – Detector de Chromium/Electron incrustado

`PCHealth.Core/Apps/EmbeddedBrowserDetector.cs` y su comprobación `EmbeddedChromiumCheck`.

1. **Búsqueda en disco.** Rutas: `Program Files`, `Program Files (x86)`, `%LOCALAPPDATA%\Programs`,
   `%LOCALAPPDATA%\*` hasta 3 niveles (Discord, Slack y Teams se instalan ahí con Squirrel) y las bibliotecas de Steam.
   La firma se reconoce por los archivos:
   - Electron: `resources\app.asar` + `v8_context_snapshot.bin` (o `chrome_100_percent.pak`)
   - CEF: `libcef.dll`
   - NW.js: `nw.dll`
   - Qt WebEngine: `Qt5WebEngineCore.dll` / `Qt6WebEngineCore.dll`
   Squirrel deja carpetas `app-x.y.z` antiguas: se cuentan como espacio recuperable.
2. **Versión de Chromium.**
   - CEF: la versión de archivo de `libcef.dll` incluye `chromium-NNN.x.y.z`.
   - Electron: buscar la cadena `Chrome/NNN.x.y.z` en el ejecutable (lectura en flujo, sin cargar el archivo entero).
   - Compararla con la estable actual. **Modo sin red:** una tabla incluida con la fecha de salida de cada versión mayor, para decir «Chromium 114, de hace ~18 meses».
     Consultar la versión en línea es opcional y lo activa el usuario.
3. **Procesos.** `Win32_Process` (`ProcessId`, `ParentProcessId`, `ExecutablePath`, `CommandLine`):
   agrupar el árbol de procesos por aplicación, identificar los tipos `--type=renderer|gpu-process|utility`
   y sumar la memoria privada (`Process.PrivateMemorySize64`). `msedgewebview2.exe` se atribuye a su aplicación padre.
4. **Arranque automático.** Cruzar con las claves `Run` y `RunOnce` (de usuario y del equipo), la carpeta Inicio y `StartupApproved`
   (si está desactivada desde el Administrador de tareas).
5. **Alternativas.** Tabla editable (JSON incluido) de aplicaciones que tienen versión web o PWA: Discord, Slack, Teams, Spotify, Notion, WhatsApp…

**Interfaz:** tarjeta «Navegadores escondidos» con una fila por aplicación: icono, motor, versión, antigüedad, espacio en disco, memoria en uso, procesos, si arranca con Windows y alternativa.
Total arriba: «9 copias · 2,1 GB en disco · 1,4 GB de RAM ahora».
**Tests:** detección sobre carpetas falsas creadas en el directorio temporal y extracción de versión sobre binarios de prueba.

---

## Fase 8 – Rendimiento oculto

Cada punto es una `IHealthCheck` independiente.

| Comprobación | Fuente | Notas |
|---|---|---|
| Coste del arranque | Registro `Microsoft-Windows-Diagnostics-Performance/Operational`: eventos 100 (tiempo de arranque), 101 (aplicación lenta), 102 (controlador), 103 (servicio) | Leer este registro necesita administrador. Mostrar tendencia y culpables con sus ms. |
| Runtimes duplicados | Claves de desinstalación (`Uninstall`, 32 y 64 bits): JRE/JDK, Python, Node, VC++ Redist; `dotnet --list-runtimes` o carpetas `dotnet\shared` | Mostrar número y tamaño. Avisar solo de los claramente sobrantes (versiones sin soporte). |
| Programas de actualización y tareas residentes | Programador de tareas (COM `Schedule.Service`): disparadores frecuentes, al iniciar sesión, al arrancar | Lista de fabricantes conocidos (Google, Adobe, OEM). |
| Errores de hardware WHEA | Registro `System`, proveedor `Microsoft-Windows-WHEA-Logger` | Agrupar por componente (CPU, PCIe, memoria). Gravedad Crítica si se repiten. |
| Pantallazos azules y apagados bruscos | `System`: 1001 (BugCheck), 41 (Kernel-Power); minivolcados en `C:\Windows\Minidump` | Código de parada con su explicación. |
| Fiabilidad | `Win32_ReliabilityRecords` | Bloqueos por aplicación en los últimos 30 días. |
| Batería | `root\WMI`: `BatteryStaticData.DesignedCapacity`, `BatteryFullChargedCapacity`, `BatteryCycleCount` | Desgaste en %, como en los SSD. Solo en portátiles. |
| Opciones de Windows | `Win32_DeviceGuard` (VBS/HVCI), plan de energía activo (`powercfg /getactivescheme` o API), Game Mode, HAGS (registro) | Solo informa. Explicar las consecuencias de seguridad y no recomendar desactivar VBS sin contexto. |
| Controladores antiguos | `Win32_PnPSignedDriver` (`DriverDate`) de la GPU y el chipset | Avisar si tienen más de un año. |

**Tests:** parseadores de eventos con XML de ejemplo y cálculo del desgaste de batería.

---

## Fase 9 – Análisis de espacio avanzado

| Tarea | Detalle |
|---|---|
| Basura conocida | Catálogo en `Core/Scanning/KnownLocations.cs`: `%TEMP%`, `SoftwareDistribution\Download`, `Windows.old`, `MEMORY.DMP` y `Minidump`, cachés de sombreadores (DirectX, NVIDIA `DXCache/GLCache`, AMD), cachés de navegadores, npm/pip/NuGet/Gradle/Cargo, `node_modules`, `hiberfil.sys`, discos de WSL y Docker (`ext4.vhdx`, `docker_data.vhdx`) con el tamaño del archivo frente al ocupado dentro. Se mide con el escáner existente, solo esas carpetas. |
| Filtro por antigüedad | Filtros en la App: tamaño mínimo y «sin modificar desde» (usa `LastWriteUtc`, que ya está en `FsNode`). Vista de lista plana con los resultados. |
| Archivos duplicados | `DuplicateFinder` sobre el árbol ya escaneado: agrupar por tamaño (> 1 MB) → hash de los primeros y últimos 64 KB → hash completo con xxHash3 (`System.IO.Hashing`). Se puede cancelar y muestra progreso. Avisar de que los enlaces duros no son duplicados (comparar `FileId`). |
| Lectura de la MFT | `MftScanner` con `FSCTL_ENUM_USN_DATA` sobre el volumen. Necesita administrador y NTFS. Reconstruye el árbol a partir de los FRN de padre e hijo. Tamaños: atributo `$DATA` mediante `FSCTL_GET_NTFS_FILE_RECORD`, o una segunda pasada ligera. Si no se puede, se usa el escáner actual. Medir frente a `DiskScanner` (objetivo: un C: completo en menos de 10 s). |

**Tests:** el buscador de duplicados sobre un árbol en memoria y el catálogo de rutas con variables de entorno.
La MFT se prueba con una prueba de integración marcada `[Trait("Requires","Admin")]`.

---

## Fase 10 – Interfaz y aspecto

1. **Tema.**
   - Pasar todos los colores fijos (`App.xaml` y los que están en línea en `MainWindow.xaml`) a recursos `DynamicResource` en `Theme/Light.xaml` y `Theme/Dark.xaml`.
   - Seguir el tema de Windows (`AppsUseLightTheme` en el registro, con cambios en vivo por `SystemEvents.UserPreferenceChanged`).
   - Probar el `ThemeMode` Fluent de WPF (.NET 9+) con Mica. Si da problemas, aplicar Mica a mano con `DwmSetWindowAttribute(DWMWA_SYSTEMBACKDROP_TYPE)`.
   - Cambiar Segoe MDL2 por Segoe Fluent Icons, con MDL2 como respaldo en Windows 10.
2. **Panel general** como primera pestaña: puntuación del equipo (fase 6), tarjetas de estado (discos, temperaturas, RAM, espacio, arranque) y «Las 3 cosas que deberías hacer».
3. **Treemap.**
   - Nombres sobre los rectángulos grandes (`FormattedText` con recorte).
   - Leyenda de extensiones encima del mapa.
   - Menú del botón derecho: abrir, copiar ruta, mostrar en el Explorador, subir. La acción «subir» pasa a botón o a la tecla Retroceso.
   - Ruta de navegación clicable.
   - Animación al hacer zoom (interpolando los rectángulos, unos 150 ms).
4. **Pestaña Salud.**
   - Indicador circular de vida.
   - Explicación sencilla de cada atributo SMART: diccionario de textos junto a `AtaAttributeNames`.
   - Valor bruto en hexadecimal o decimal.
   - Filtro «solo atributos importantes».
5. **Estados de carga.**
   - Mostrar `IsLoading` con tarjetas de esqueleto.
   - Escaneo con barra de porcentaje: bytes escaneados frente al espacio usado del volumen.
6. **Iconos del sistema** en el árbol con `SHGetFileInfo` (`SHGFI_USEFILEATTRIBUTES`), guardados en caché por extensión.
7. **Exportar informe:** HTML autocontenido o Markdown, y «Copiar resumen» al portapapeles. Opción para ocultar los números de serie (privacidad al pegarlo en foros).

---

## Fase 11 – Sensores (antigua fase 5)

- Añadir **LibreHardwareMonitorLib**: temperaturas de CPU y GPU, ventiladores, voltajes y carga.
  Ojo: algunos sensores necesitan su controlador de kernel (PawnIO o WinRing0), que algunos antivirus marcan.
  Hay que decidir cuál usar y explicarlo en la interfaz.
- Interfaz: gráficas en vivo (últimos 5 minutos) y avisos de temperatura alta o de limitación térmica.

## Fase 12 – Historial, tendencias y alertas (antigua fase 6)

- **SQLite** (`Microsoft.Data.Sqlite`) en `%LOCALAPPDATA%\PCHealth\history.db`. Una medición diaria con:
  atributos SMART clave por número de serie, ocupación de cada volumen, puntuación, hallazgos y tiempo de arranque.
- **Tendencias:** regresión lineal sobre los últimos 30 días para avisar de cosas como «C: se llenará en ~3 meses»
  o «los sectores reasignados han subido de 0 a 8 esta semana».
- **Gráficas** en Salud y en el panel general.
- **Alertas:** icono en la bandeja del sistema y notificaciones de Windows
  (`Microsoft.Toolkit.Uwp.Notifications` o la API de notificaciones del Windows App SDK).

## Fase 13 – Servicio en segundo plano

- Proyecto `PCHealth.Service` (Worker Service con `UseWindowsService`) que se ejecuta como `LocalSystem`:
  lee SMART de SATA y los registros de eventos sin pedir permisos de administrador cada vez, y guarda el historial.
- Comunicación con la App por named pipe, con una ACL que permita solo al usuario interactivo.
  La App sigue funcionando sin el servicio, con menos datos.

## Fase 14 – Acciones y distribución

- **Modo de acciones (opcional y desactivado por defecto):**
  - borrar a la Papelera (`FileSystem.DeleteFile` con `RecycleOption.SendToRecycleBin`);
  - vaciar cachés conocidas;
  - desactivar el arranque automático de una aplicación (`StartupApproved`, se puede deshacer);
  - abrir el desinstalador de una aplicación.
  Siempre con vista previa, confirmación y un registro de lo que se ha hecho.
- **Distribución:**
  - publicación autocontenida en un solo archivo;
  - instalador: **WiX** (permite registrar el servicio de la fase 13; MSIX limita los servicios);
  - manifiesto en winget;
  - firma de código;
  - actualizaciones automáticas (Velopack o comprobar las releases de GitHub).
- **CI:** GitHub Actions con `dotnet build` y `dotnet test` en `windows-latest` y artefacto de publicación por cada tag.

---

## Decisiones pendientes

1. **Controlador de sensores** en la fase 11: PawnIO, WinRing0 o solo sensores sin controlador.
2. **Consultar versiones de Chromium en línea** (fase 7): activado o no por defecto.
3. **Instalador** (fase 14): WiX (con servicio) o MSIX (sin servicio, más sencillo).
4. **Alcance del modo de acciones:** si entra o PCHealth se queda solo como diagnóstico.
