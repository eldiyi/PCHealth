# PCHealth

Programa para Windows que revisa la salud del equipo y explica en lenguaje sencillo qué conviene hacer:
discos, memoria, temperaturas, espacio, arranque, aplicaciones, seguridad y copias de seguridad, con una nota de 0 a 100.

- **Solo lectura por defecto.** Nada se borra ni se cambia salvo que actives el *modo de acciones*, y siempre con
  vista previa, confirmación y registro.
- **Funciona sin administrador.** Lo que necesita permisos lo indica en lugar de fallar (o se lo pide al servicio).
- **Interfaz en español**, tema claro y oscuro.

**Stack:** C# / .NET 10 (`net10.0-windows`), WPF con MVVM (CommunityToolkit.Mvvm), xUnit, WiX para el instalador.

> Este README es la referencia de **qué hace la aplicación**. Cada cambio que añada, quite o modifique una
> funcionalidad tiene que actualizar la sección [Funcionalidades](#funcionalidades) y el
> [historial](#historial-de-cambios). Las normas para trabajar en el código están en [CLAUDE.md](CLAUDE.md).

---

## Funcionalidades

### Resumen
- Nota del equipo (0-100) con su valoración (Excelente ≥ 90, Bien ≥ 75, Mejorable ≥ 50, Necesita atención), barra y resumen.
- Bajo la nota, el estado en una o dos frases: qué es urgente, qué conviene mirar y cuántas cosas lo mejorarían. «Revisar de nuevo» repite el diagnóstico.
- La primera vez, una tarjeta de bienvenida explica en tres frases qué hace la aplicación; «Entendido» la quita para siempre.
- Cinco tarjetas de estado y «Las 3 cosas que deberías hacer».
- «Arreglar todo lo seguro»: junta en una sola confirmación los atajos sin riesgo (vaciar cachés, plan de energía, Modo juego).
- Gráfica de la nota de los últimos 30 días y tendencias (unidades que se llenarán, contadores SMART que suben, desgaste NVMe, arranques más lentos).
- Exportar informe en HTML o Markdown y «Copiar resumen», con opción de ocultar números de serie.
- Enlace «¿Cómo se calcula?» que lleva a la explicación de la nota.

### Diagnóstico
- Comprobaciones en paralelo, cada una con tiempo límite y errores aislados (`IHealthCheck` + `DiagnosticRunner`).
- Cada hallazgo explica por qué importa, cómo arreglarlo y ofrece atajos (abrir carpeta o ajuste de Windows, ir a otra pestaña, vaciar, «Ya lo he solucionado»…).
- **«¿Cómo se calcula la nota?»**: desglose por categoría («Así sale tu nota») y reglas.
  - Se parte de 100. Crítico −40, Aviso −15, Sugerencia −5, Información 0.
  - Cada categoría resta como mucho 50.
  - Entre todas, las sugerencias restan como mucho 15: son mejoras, no problemas.
  - Topes por comprobación: aplicaciones con Chromium propio −8 como mucho; copias de seguridad −10 como mucho.
  - Los hallazgos dados por solucionados no cuentan.
- Comprobaciones:
  | Categoría | Qué mira |
  |---|---|
  | Discos | Salud SMART, temperatura por tipo de disco |
  | Almacenamiento | TRIM, configuración, enlace PCIe por debajo de su velocidad |
  | Memoria | XMP/EXPO desactivado, canales de RAM, resultado de la prueba de memoria de Windows |
  | Espacio | Espacio libre, basura conocida |
  | Arranque | Tiempo de arranque y culpables, programas al iniciar sesión (sin duplicados ni componentes de Windows), tareas programadas frecuentes |
  | Aplicaciones | Chromium/Electron incrustado y desactualizado, runtimes sin soporte o repetidos (.NET sin soporte solo informa), aplicaciones que fallan |
  | Sistema | Pantallazos azules (código explicado), apagados bruscos (aparte los de suspensión o hibernación), errores WHEA, batería, controlador de la gráfica, controladores de red, sonido, Bluetooth, almacenamiento o chipset con más de 3 años, opciones de Windows, red (cable a 100 Mb/s, Wi-Fi con poca señal o de estándar antiguo) |
  | Seguridad | Windows Update y reinicios pendientes, antivirus y firewall, **copias de seguridad** (OneDrive, Historial de archivos, puntos de restauración) |

### Salud del hardware
- Inventario: CPU, RAM, GPU, discos físicos (tipo, bus) y volúmenes.
- SMART detallado con explicación de cada atributo; NVMe sin administrador (IOCTL), SATA con administrador o a través del servicio.
- Anillo de vida del disco, evolución de cada volumen y filtro «solo importantes».
- Vida restante en tiempo: en los SSD, cuánto le queda a tu ritmo de uso («A tu ritmo, le quedan unos 9 años»), con el desgaste y las horas al día del historial; en los discos mecánicos, cuánto tiempo llevan encendidos y desde cuándo conviene vigilarlos.
- Discos USB externos: lee su SMART a través de la caja o el adaptador USB a SATA (SAT, como CrystalDiskInfo); los adaptadores USB a NVMe no lo permiten.
- Prueba de memoria RAM: la tarjeta Memoria dice cuándo se pasó el Diagnóstico de memoria de Windows y si encontró errores, con «Probar la memoria» (pide administrador y prueba la RAM al reiniciar). También se ofrece en los pantallazos azules y errores WHEA de memoria.
- Prueba de velocidad de cada disco: lectura y escritura de archivos grandes y lectura de archivos pequeños, comparadas con lo normal para su tipo y conexión (USB 2.0, SATA II, enlace PCIe), con el motivo si va lento. Usa un archivo temporal (1 GB, 256 MB en modo ligero) que se borra al terminar.

### Sensores
- Temperaturas, cargas y ventiladores con LibreHardwareMonitor; gráficas en vivo de los últimos 5 minutos. Con dos gráficas, las tarjetas principales muestran la dedicada.
- Avisos de temperatura alta, limitación térmica y ventilador parado.
- Los sensores y la lista de procesos solo se leen con la pestaña delante: con otra pestaña, la ventana minimizada o en la bandeja, la app no gasta CPU en ellos.
- Controlador PawnIO (firmado, se instala aparte). PCHealth no usa WinRing0; sin controlador oculta los valores que serían inventados.
- El aviso de PawnIO o de administrador se cierra con su «x» y no vuelve mientras la situación sea la misma; si cambia (por ejemplo, se instala PawnIO pero falta abrir como administrador), sale el aviso nuevo.
- **«Qué consume ahora»**: memoria y CPU de cada aplicación, sumando todos sus procesos.
  - Se actualiza cada 2 segundos (5 en modo ligero) y se puede ordenar por columna.
  - La memoria es la privada, como en el Administrador de tareas.
  - Nombra con claridad los procesos de Windows que confunden y explica algunos, como la memoria comprimida o las máquinas virtuales.
  - Se abre desde «Ver qué la consume» en la tarjeta Memoria del Resumen.
- **«Red e Internet»**: cada conexión activa (cable o Wi-Fi) con su velocidad con el router y, en Wi-Fi, la señal, la red y el estándar (Wi-Fi 4, 5, 6…), con consejos si algo frena.
  - «Comprobar conexión»: lo que tardan en responder el router, Internet (1.1.1.1) y el DNS, y si se pierde algo, con un veredicto que dice dónde está el problema.
  - «Medir velocidad de descarga»: baja un archivo de prueba de Cloudflare unos segundos (como mucho 100 MB, 25 en modo ligero) y explica qué da de sí esa velocidad.
  - Solo se lee con la subpestaña delante; las pruebas solo se lanzan con su botón.

### Navegadores escondidos
- Detecta aplicaciones con su propia copia de Chromium (Electron, CEF, Qt WebEngine, NW.js), en Archivos de programa, AppData, Steam, Epic y la Store.
- Versión de Chromium y antigüedad, espacio en disco, RAM ahora, si arranca con Windows y alternativas web.
- Tabla ordenable por nombre, motor, disco, RAM y arranque.
- «Buscar actualizaciones» con winget y botón «Actualizar» por aplicación.
- Al abrir la app se reutiliza la búsqueda de las últimas 24 h si ninguna de las carpetas encontradas ha cambiado (`%LOCALAPPDATA%\PCHealth\chromium-installs.json`); la memoria, los procesos y el arranque se leen siempre en directo. «Volver a analizar» busca de nuevo en todo el disco.

### Espacio en disco
- Escaneo paralelo en SSD y de un solo hilo en discos mecánicos, para que el cabezal no salte de un sitio a otro (o lectura directa de la MFT con administrador); árbol de carpetas y treemap con zoom.
- Tipos de archivo, archivos grandes por antigüedad, duplicados (tamaño → hash de extremos → xxHash) y «Basura conocida» (28 ubicaciones con nivel de seguridad).
- «Espacio que no se ve»: lo que Windows da por ocupado y el análisis no puede leer sin administrador (puntos de restauración, carpetas protegidas…) aparece como un bloque gris en el mapa y en el árbol, con accesos a Puntos de restauración y a Almacenamiento de Windows.
- Archivos de OneDrive solo en la nube: se marcan «(solo en la nube)» y no se cuentan como espacio ocupado.
- «Volver a analizar esta carpeta» (clic derecho en el mapa) actualiza solo esa carpeta y dice cuánto ha cambiado.
- Qué ha crecido desde el último análisis de la misma carpeta o unidad: cuánto más (o menos) ocupa y las carpetas que más han crecido. Cada análisis guarda un pequeño resumen con los tamaños de las carpetas grandes (sin nombres de archivos) en `%LOCALAPPDATA%\PCHealth\analisis`.
- Las limpiezas de Windows que necesitan administrador (Windows Update, Windows.old, volcados…) llevan a «Abrir en Windows», que las hace sin que PCHealth pida permisos.
- Con el modo de acciones: enviar a la Papelera, vaciar cachés, borrar `node_modules` y dejar archivos o carpetas de OneDrive solo en la nube.

### Actualizaciones
- Pregunta a winget qué programas del equipo tienen versión nueva (la primera vez que se abre la pestaña; buscar no instala nada).
- Lista con casillas, versión instalada y nueva; «Actualizar» por fila o «Actualizar N seleccionadas» en una sola ventana de winget.
- «Desinstalar» por fila, para quitar lo que ya no usas en vez de actualizarlo: abre el desinstalador del propio programa y, cuando el programa desaparece de «Aplicaciones instaladas», lo quita de la lista (si se cancela, se queda).
- **Restos al desinstalar**: después, busca las carpetas que el programa ha dejado en AppData, ProgramData y Archivos de programa y ofrece enviarlas a la Papelera. Solo propone carpetas con el nombre del programa o de su carpeta de instalación; nunca la del fabricante entera, carpetas generales, lo que use otro programa instalado ni programas de Microsoft.
- **«Qué trae»**: flecha que despliega un resumen de las novedades de la versión (de la ficha de winget, sin autores ni cambios internos) y enlace a las notas completas.

### Modo de acciones
- Desactivado por defecto (casilla arriba a la derecha). Cada acción enseña qué se va a tocar, cuánto ocupa y cómo deshacerla.
- Acciones: Papelera, vaciar cachés, quitar o volver a poner programas del inicio (reversible), plan de energía Equilibrado, Modo juego, desinstalar, actualizar con winget.
- **Punto de restauración**: antes de desinstalar o actualizar, la confirmación ofrece (marcado) crear un punto de restauración de Windows. Pide permiso de administrador solo para ese paso; si ya hay uno de menos de 24 h, se reutiliza.
- Registro de acciones en `%LOCALAPPDATA%\PCHealth\acciones.log` (`pchealth acciones`).

### Historial, servicio y bandeja
- Una medición al día en SQLite (`%LOCALAPPDATA%\PCHealth\history.db`) y tendencias de 30 días.
- Servicio de Windows opcional (`PCHealth.Service`): mide a diario aunque no se abra la app y da SMART SATA y arranques sin administrador, por una tubería con nombre de solo lectura. Se instala o se pone en marcha desde Ajustes (con el modo de acciones; Windows pide administrador solo para ese paso). La versión portable no lo trae: para tenerlo, el instalador `.msi`.
- Icono en la bandeja y notificaciones con cada tendencia nueva. Su menú enseña la puntuación, la temperatura del disco más caliente y el espacio libre del disco de Windows, y tiene «Revisar mi PC» y «Ajustes».
- **Arrancar con Windows** (opcional): se abre escondida en la bandeja, hace la primera revisión pasado minuto y medio para no frenar el inicio y vuelve a revisar cada 12 horas mientras la ventana no está abierta. Si la copia portable cambia de sitio, el arranque se corrige solo al abrirla.
- **Seguir en la bandeja al cerrar** (opcional): la cruz esconde la ventana; la primera vez una notificación explica que se cierra del todo con «Salir» en el menú del icono.
- Solo una PCHealth abierta a la vez: abrirla de nuevo enseña la que ya estaba.
- Aviso de versión nueva consultando las versiones de GitHub (desactivable en Ajustes).

### Ajustes
- Se abren con el engranaje de arriba a la derecha o desde el menú del icono de la bandeja. Se guardan al momento en `%LOCALAPPDATA%\PCHealth\ajustes.json`.
- Al encender el equipo (arrancar con Windows), al cerrar la ventana (seguir en la bandeja), avisos (notificaciones y versión nueva), tema (como Windows, claro u oscuro, cambia al momento), modo ligero (automático, activado o desactivado, la próxima vez que se abra), servicio en segundo plano (estado y botón para instalarlo o ponerlo en marcha) y «Abrir la carpeta de datos».
- **Tamaño del texto**: como Windows (Configuración › Accesibilidad › Tamaño del texto), normal, grande (115 %) o muy grande (130 %). Agranda texto, botones e iconos a la vez y cambia al momento.
- Tarjeta **Teclado** con los atajos.

### Accesibilidad
- **Contraste legible**: las pruebas comprueban que cada texto tiene al menos 4,5:1 sobre su fondo y los colores de estado (bien, precaución, mal) al menos 3:1, en los dos temas. El texto sobre un color de estado se elige blanco u oscuro según cuál se lea mejor.
- **Alto contraste de Windows**: con un tema de contraste activado, PCHealth usa sus colores (fondo, texto, enlaces, selección) y cambia al momento si se activa o desactiva. Para verlo sin tocar Windows: `PCHealth.App.exe --tema contraste`.
- **Teclado**: un marco de color enseña dónde estás al moverte con Tab. Ctrl + 1 a 7 van a cada pestaña, F5 vuelve a revisar el equipo y Ctrl + , abre los ajustes.
- **Narrador y lectores de pantalla**: los botones de solo icono, las listas desplegables y las casillas tienen nombre, y los mensajes de estado («Analizando…», «Hecho») se leen solos al cambiar.
- `PCHealth.App.exe --texto 100|115|130` fuerza el tamaño del texto (para pruebas y capturas).

### Consumo de recursos
- Pensada para equipos modestos: el análisis de la basura conocida y la búsqueda de apps con Chromium corren con prioridad baja de CPU y disco, para no frenar lo que estés haciendo.
- Recolector de memoria de .NET ajustado para ocupar menos RAM (app, servicio y línea de órdenes).
- **Modo ligero** automático con 8 GB de memoria o menos, o con Windows en un disco duro mecánico: sensores cada 2 segundos, procesos cada 5 y sin animaciones. Sensores avisa cuando está activo. Se puede forzar en Ajustes o con `PCHealth.App.exe --ligero si|no`.

### Línea de órdenes (`pchealth`)
`diagnostico [--json]`, `navegadores [--json]`, `espacio C: [--top N] [--profundidad N] [--comparar]`, `basura`, `sensores`,
`historial`, `acciones`, `servicio estado|instalar|desinstalar`, `velocidad C: [--ligero]`, `red [--descarga] [--ligero]`, `version`.

---

## Estructura

```
src/
  PCHealth.Core/     Lógica: modelos, lectura de datos (WMI, SMART, eventos, registro), diagnóstico, acciones, escaneo
  PCHealth.App/      Aplicación de escritorio (WPF, MVVM)
  PCHealth.Cli/      Aplicación de consola
  PCHealth.Service/  Servicio de Windows (medición diaria y datos de administrador)
tests/PCHealth.Tests/ Pruebas xUnit
installer/           Instalador MSI (WiX)
packaging/winget/    Plantillas de los manifiestos de winget
build/               publish.ps1, winget.ps1 y make-icon.py
docs/PLAN.md         Plan detallado de las fases 5 a 14
```

## Compilar y probar

Requisitos: Windows 10/11 x64 y el SDK de .NET 10.

```powershell
dotnet build PCHealth.slnx
dotnet test
dotnet run --project src/PCHealth.App                     # aplicación
dotnet run --project src/PCHealth.Cli -- diagnostico      # diagnóstico en consola
```

Opciones de la aplicación útiles para probar: `--pestana resumen|diagnostico|salud|sensores|navegadores|espacio|actualizaciones|ajustes`,
`--tema claro|oscuro`, `--captura archivo.png` (guarda una captura y se cierra), `--bandeja` (arranca escondida, como al encender el equipo).
`--tema` y `--ligero` mandan sobre lo elegido en Ajustes.

Para leer SMART de discos SATA e incluir carpetas protegidas, ejecuta como administrador (o instala el servicio).

## Publicar

```powershell
./build/publish.ps1 -Version 1.2.3 -Repository propietario/PCHealth
```

Deja en `artifacts/` la app y la CLI portables (un `.exe` autocontenido cada una) y `PCHealth-<versión>-x64.msi`,
que instala app, CLI (en el PATH) y servicio. Al subir una etiqueta `vX.Y.Z`, GitHub Actions compila, prueba,
firma si hay certificado (secretos `SIGNING_CERT_BASE64` y `SIGNING_CERT_PASSWORD`), genera los manifiestos de winget y crea la versión.
Los ejecutables todavía **no están firmados**, así que Windows SmartScreen avisa al abrirlos.

## Colaborar

1. Crea una rama desde `main` (`git switch -c mi-cambio`).
2. Haz el cambio con sus pruebas; `dotnet build` y `dotnet test` tienen que pasar.
3. Actualiza este README (Funcionalidades e historial) si cambia lo que hace la aplicación.
4. Abre un pull request; CI compila y pasa las pruebas.
5. Lo que solo se puede comprobar a mano (reinicios, discos USB, desinstalaciones reales…) se apunta en
   [docs/pruebas-manuales.md](docs/pruebas-manuales.md) para probarlo antes de publicar.

---

## Historial de cambios

### En curso
- Números y fechas siempre en formato español («23,0 GB») aunque Windows esté en otro idioma.
- Pruebas estables en GitHub Actions (servidor en inglés y más lento).
- Nota más justa: entre todas, las sugerencias restan como mucho 15 («Tope de sugerencias» en «Así sale tu nota»).
- Programas al iniciar sesión: se juntan las entradas del mismo programa (tareas por usuario de HP, OneDrive y su lanzador…) y no se cuentan los componentes de Windows y controladores.
- Los apagados mientras el equipo estaba suspendido o hibernando se cuentan aparte, como información o sugerencia, y no como aviso.
- Las versiones de .NET sin soporte se agrupan por versión y solo informan: las instalan los programas y quitarlas puede romperlos.
- Navegadores escondidos: nombres más claros para carpetas genéricas («Epic Games Launcher» en vez de «Launcher»).
- Equipos con gráfica integrada y dedicada: los pantallazos azules de la gráfica nombran los controladores de las dos, dicen cuál falta por actualizar y ofrecen la descarga de cada fabricante; el aviso de controlador antiguo dice de qué gráfica es; Sensores muestra la dedicada.
- Servicio: dependencias actualizadas a la 11.0.1 (corrige una vulnerabilidad de System.Text.Json).
- Espacio en disco: el árbol de carpetas se lee en el tema oscuro.
- Actualizaciones: botón «Desinstalar» en cada programa (también encuentra los de nombre largo, que winget recorta).
- Sensores: nueva vista «Qué consume ahora», con la memoria y la CPU de cada aplicación; se llega desde la tarjeta Memoria del Resumen.
- Sensores: el aviso de PawnIO o de administrador se puede cerrar con una «x».
- Menos consumo: Sensores no lee nada si no está delante o la ventana está minimizada; el arranque gasta en torno a la mitad de CPU al reutilizar la búsqueda de apps con Chromium; los análisis automáticos van con prioridad baja; Espacio en disco usa un solo hilo en discos mecánicos; menos RAM en la app, el servicio y la línea de órdenes.
- Modo ligero automático para equipos con 8 GB de memoria o menos, o con Windows en un disco mecánico.
- Espacio en disco: el espacio que Windows da por ocupado y no se puede leer sale como «Espacio que no se ve» (bloque gris) con su explicación; los archivos de OneDrive solo en la nube ya no cuentan como ocupados; «Volver a analizar esta carpeta»; «Dejar solo en la nube» para carpetas de OneDrive; «Abrir en Windows» para las limpiezas que piden administrador.
- Salud del hardware: vida restante de cada disco contada en tiempo, SMART de discos USB externos y prueba de velocidad explicada (también `pchealth velocidad C:`).
- Sensores: nueva vista «Red e Internet», con la conexión (cable o Wi-Fi, señal y estándar), una prueba de conexión que dice si falla el router, Internet o el DNS y la velocidad de descarga (también `pchealth red`). El diagnóstico avisa de cables a 100 Mb/s y de Wi-Fi con poca señal o antiguo.
- Actualizaciones: tras desinstalar un programa, ofrece enviar a la Papelera las carpetas que ha dejado.
- Papelera: si algo no cabe en ella, Windows pregunta antes de borrarlo del todo.
- Prueba de memoria RAM: el diagnóstico enseña el resultado del Diagnóstico de memoria de Windows y Salud del hardware tiene «Probar la memoria»; los pantallazos azules y errores WHEA de memoria ofrecen la prueba.
- Diagnóstico: aviso de controladores antiguos (red, sonido, Bluetooth, almacenamiento, chipset…) con más de 3 años, sin contar los de Windows.
- Bandeja: el menú del icono enseña la puntuación y el espacio libre, y tiene «Revisar mi PC».
- Resumen: el estado del equipo en una o dos frases bajo la nota y «Revisar de nuevo»; la bandeja enseña también la temperatura del disco más caliente.
- Primer arranque: tarjeta de bienvenida que explica qué hace la aplicación y que no cambia nada sin preguntar.
- Espacio en disco: qué ha crecido desde el último análisis y qué carpetas más.
- Ajustes (engranaje arriba a la derecha y en el menú de la bandeja): arrancar con Windows en la bandeja, seguir en la bandeja al cerrar, avisos, tema, modo ligero, servicio y carpeta de datos.
- Bandeja: con la ventana cerrada en la bandeja, vuelve a revisar el equipo cada 12 horas y avisa de lo que empeore; solo una PCHealth abierta a la vez.
- Servicio en segundo plano: se instala o se pone en marcha desde Ajustes, sin abrir una consola (también lo usa `pchealth servicio instalar`).
- Accesibilidad: textos y colores de estado con contraste suficiente en los dos temas (lo comprueban las pruebas); verde y ámbar algo más oscuros para leerse mejor.
- Accesibilidad: respeta el alto contraste de Windows y cambia al momento al activarlo.
- Accesibilidad: marco de foco visible con el teclado y atajos Ctrl + 1 a 7 (pestañas), F5 (volver a revisar) y Ctrl + , (ajustes); tarjeta «Teclado» en Ajustes.
- Accesibilidad: el Narrador lee el nombre de los botones de icono, listas y casillas, y anuncia los mensajes de estado.
- Ajustes: «Tamaño del texto», que sigue el de Windows o se fija en normal, grande o muy grande.

### 0.16.0
- Pestaña **Actualizaciones** (winget) con «Qué trae» para cada versión nueva.
- **Punto de restauración** antes de desinstalar o actualizar.
- Comprobación de **copias de seguridad** (tope de −10 en la nota).
- Explicación de la nota en Diagnóstico («¿Cómo se calcula la nota?»).
- Navegadores escondidos: tabla ordenable, buscar y aplicar actualizaciones con winget; Chromium propio resta como mucho 8.
- Rediseño visual: paleta petróleo, nota con número grande y barra, nuevo icono.

### 0.15.0
- Atajos en todos los hallazgos, «Arreglar todo lo seguro», progreso del análisis y comprobaciones de seguridad (Windows Update, antivirus, firewall).

### Fases 0-14 (hasta 0.14.0)
- 0-4: esqueleto, inventario, SMART, analizador de espacio, interfaz WPF con treemap.
- 5-6: comprobaciones de hardware y motor de diagnóstico con nota.
- 7: detector de Chromium/Electron incrustado.
- 8: rendimiento oculto (arranque, BSOD, WHEA, runtimes, batería).
- 9: espacio avanzado (basura conocida, duplicados, MFT).
- 10: tema claro/oscuro, Resumen e informes.
- 11: sensores. 12: historial y tendencias. 13: servicio en segundo plano.
- 14: modo de acciones, instalador MSI, winget y GitHub Actions.

Detalle de cada fase en [docs/PLAN.md](docs/PLAN.md).
