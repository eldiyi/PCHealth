# PCHealth

Herramienta para Windows que reúne en un solo programa la salud del hardware
(al estilo CrystalDiskInfo) y el análisis de espacio en disco (al estilo WinDirStat).

**Stack:** C# / .NET 10 (`net10.0-windows`). Solo lectura: el programa nunca escribe en los discos.

## Estructura

```
src/
  PCHealth.Core/   Lógica pura: modelos, recogida de datos (WMI, SMART…), cálculos
  PCHealth.Cli/    App de consola para probar el núcleo
```

La interfaz gráfica (fase 4) será otro proyecto que reutilice `PCHealth.Core`.

## Uso

```powershell
dotnet run --project src/PCHealth.Cli
```

## Hoja de ruta

- [x] **Fase 0** – Esqueleto de la solución y repositorio git
- [x] **Fase 1** – Inventario: CPU, RAM, GPU, discos físicos (tipo, bus, salud de Windows) y volúmenes
- [ ] **Fase 2** – Salud SMART detallada (atributos, temperatura, horas, desgaste NVMe) y evaluación Bueno/Precaución/Malo
- [ ] **Fase 3** – Analizador de espacio: escaneo recursivo, tamaño por carpeta y por extensión
- [ ] **Fase 4** – Interfaz gráfica (WPF): panel de salud + treemap
- [ ] **Fase 5** – Sensores de temperatura y ventiladores (LibreHardwareMonitor)
- [ ] **Fase 6** – Historial en SQLite, tendencias y alertas
