# CLAUDE.md

Guía para quien trabaje en PCHealth (personas o agentes como Claude Code). Qué hace la aplicación: [README.md](README.md).

## Regla de oro: el README se mantiene al día

Cada cambio que añada, quite o cambie una funcionalidad visible (pestaña, comprobación, acción, regla de la nota,
orden de la CLI, opción) **actualiza en el mismo commit**:
1. la sección «Funcionalidades» del README, y
2. el «Historial de cambios» (en la versión en curso, arriba del todo).

Si cambian las reglas de la nota (penalizaciones o topes), actualiza también los textos de `DiagnosticsViewModel`
(«Las reglas») para que la app y el README digan lo mismo.

## Principios

- **Solo lectura por defecto.** Todo lo que cambie el equipo pasa por el modo de acciones:
  `ActionsService.RunAsync(ActionPlan, …)` enseña la vista previa, pide confirmación, ejecuta fuera del hilo de la
  interfaz y lo apunta en `ActionLog`. Nunca se borra sin Papelera salvo cachés, y se rechazan rutas generales.
- Los planes que instalan o desinstalan llevan `ChangesSystem = true` (se ofrece punto de restauración).
- **Sin administrador.** Si algo necesita permisos, se explica o se pide al servicio; no se falla.
- **La lógica va en `PCHealth.Core`**, sin WPF y con pruebas xUnit. App y CLI solo muestran.
- Las comprobaciones son `IHealthCheck` (normalmente `DataHealthCheck<T>`): la lectura se puede sustituir en las
  pruebas y `Evaluate` es estática y pura. Se registran en `DiagnosticRunner.DefaultChecks`.
- Los `CheckId` de los hallazgos son estables (se usan para «Ya lo he solucionado» y el historial).
- Procesos externos (winget, powercfg…) con `ArgumentList`, nunca concatenando texto del usuario o de fuera;
  los id de winget pasan por `WingetUpdates.IsSafeId` y los enlaces que se abren, por `SafeUrl` (solo http/https).

## Estilo de la interfaz

- Todo en **español**, en mayúscula solo la primera letra («Buscar actualizaciones», no «Buscar Actualizaciones»).
  Gravedades: Crítico, Aviso, Sugerencia, Información.
- Textos para gente de 18 a 50 años sin conocimientos técnicos: qué pasa, por qué importa y qué hacer.
  Los botones dicen lo que hacen («Actualizar 3 seleccionadas»), sin flechas «→» decorativas.
- Colores y estilos desde `Theme/Light.xaml`, `Theme/Dark.xaml` y `App.xaml` (`AccentBrush`, `GoodBrush`,
  `Card`, `Caption`, `Metric`, `PrimaryButton`, `FlatButton`, `LinkButton`…). Nada de colores fijos en el XAML.
  Acento petróleo `#0D6B73` (oscuro `#5CC3C9`). Los colores de estado de los indicadores (bueno `#24805A`,
  precaución `#B67F0A`, malo `#C4473F`, sin dato `#7C878E`) están en `PCHealth.Core.Accessibility.StatusColors`.
- Contraste: texto al menos 4,5:1 sobre su fondo y gráficos o colores de estado 3:1; `AccessibilityTests` lo comprueba
  en los dos temas. Texto sobre el acento: `OnAccentBrush`; sobre un color de estado: el conversor `TextOn`.
  Cada color nuevo de los temas necesita su papel en `HighContrastPalette` (alto contraste de Windows).
- Botones de solo icono, listas y casillas sin texto llevan `AutomationProperties.Name`; los mensajes de estado,
  `controls:LiveRegion.Announce="True"` para que el Narrador los lea.
- Tarjetas con radio 12, botones con radio 8. Números con el estilo `Metric` (cifras tabulares).

## Compilar, probar y comprobar

```powershell
dotnet build PCHealth.slnx
dotnet test
```

- Para ver un cambio de interfaz sin tocarla: `PCHealth.App.exe --pestana <nombre> --tema claro --captura salida.png`
  (pestañas: resumen, diagnostico, salud, sensores, navegadores, espacio, actualizaciones).
- Publicar: `./build/publish.ps1 -Version X.Y.Z -Repository eldiyi/PCHealth`. Si el portable está abierto como
  administrador no se puede sobrescribir: hay que cerrarlo antes.
- Los archivos de código usan CRLF y muchos llevan BOM UTF-8: al editarlos con scripts, consérvalos.

## Git

- `main` siempre compila y pasa las pruebas. Cambios en ramas y por pull request.
- Mensajes de commit en español, describiendo qué cambia para quien usa la aplicación.
- Nunca se suben certificados (`*.pfx`), `artifacts/` ni datos personales.
