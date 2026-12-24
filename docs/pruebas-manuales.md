# Pruebas manuales pendientes

Cosas que las pruebas automáticas no cubren y conviene probar a mano antes de publicar la próxima versión.
Marca cada casilla al probarla y apunta debajo lo que no salga como se espera.

**Qué versión probar**
- Todo está en `main`: actualízalo y compila.
- La app compilada queda en `src\PCHealth.App\bin\Debug\net10.0-windows\PCHealth.App.exe`.

```powershell
git switch main
```

```powershell
git pull
```

```powershell
dotnet build PCHealth.slnx
```

Algunas pruebas necesitan activar el **Modo de acciones** (casilla arriba a la derecha).

---

## Fase 4: comodidad

### Prueba de memoria RAM
- [ ] En **Salud del hardware**, la tarjeta Memoria dice «Prueba de memoria: no se ha hecho nunca».
- [ ] Pulsa «Probar la memoria».
  - Windows pide permiso de administrador y abre «Diagnóstico de memoria de Windows».
  - Si cancelas el permiso, PCHealth no muestra ningún error.
- [ ] En esa ventana elige «Reiniciar ahora y comprobar si existen problemas».
  - Tarda unos 15 a 20 minutos.
  - Guarda lo que tengas abierto antes.
- [ ] Al volver a Windows, abre PCHealth.
  - La tarjeta Memoria dice «Prueba de memoria del … : sin errores».
  - En **Diagnóstico › Memoria** aparece «La última prueba de memoria no encontró errores» como información, y la nota no baja.

### Menú del icono de la bandeja
Con PCHealth abierto, su icono está siempre en la bandeja, junto al reloj (puede estar dentro de la flecha «^»).
- [ ] Pulsa con el botón derecho en el icono de PCHealth.
  - Arriba, en gris y sin poder pulsarse, aparecen «Puntuación: N de 100» y «Libre en C:: … de …».
- [ ] Borra o copia un archivo grande y vuelve a abrir el menú: el espacio libre se ha actualizado.
- [ ] «Revisar mi PC» abre la ventana en Diagnóstico y vuelve a hacer el análisis.
  - Al terminar, la puntuación del menú coincide con la de la app.
- [ ] «Abrir PCHealth» y «Salir» siguen funcionando.

### Controladores antiguos
En este equipo todos los controladores son recientes, así que el aviso no sale.
- [ ] Si tienes a mano un PC o portátil con 4 años o más sin actualizar, ejecuta allí `pchealth diagnostico`, o abre la app en ese equipo.
  - Puede salir «N controladores tienen más de 3 años (red, sonido…)».
  - Comprueba que los nombres tienen sentido y que no aparecen controladores de Microsoft.
  - Comprueba que funcionan los botones «Abrir Actualizaciones opcionales» y «Abrir el Administrador de dispositivos».

---

## Fase 3: discos y todo en uno

- [ ] **Disco USB externo**: conecta un disco o un pendrive con caja USB a SATA y abre **Salud del hardware**.
  - Sale su tarjeta con datos SMART.
  - Si la caja es USB a NVMe, es normal que diga que no se pueden leer.
- [ ] **Medir velocidad de descarga** desde la app: **Sensores › Red e Internet**, botón «Medir velocidad de descarga».
  - Da una cifra parecida a la de un test de velocidad en el navegador.
- [ ] **Restos al desinstalar** (con el Modo de acciones activado):
  1. Instala un programa pequeño que no necesites, por ejemplo con `winget install 7zip.7zip`. Ábrelo una vez para que cree sus carpetas.
  2. En **Actualizaciones**, pulsa «Desinstalar» en ese programa.
  3. Después aparece el panel de restos con sus carpetas.
     - Comprueba que solo propone carpetas de ese programa, nunca «Program Files» entero, ni AppData entero, ni nada de Microsoft.
  4. Envíalas a la Papelera y comprueba que están allí y que se pueden restaurar.

## Fase 2: espacio en disco

- [ ] En **Espacio en disco**, analiza C:.
  - Sale el bloque gris «Espacio que no se ve» con su explicación.
- [ ] Pulsa con el botón derecho en una carpeta del mapa y elige «Volver a analizar esta carpeta».
  - Se actualiza solo esa carpeta y dice cuánto ha cambiado.
- [ ] **OneDrive** (con el Modo de acciones activado):
  - En una carpeta de OneDrive con archivos descargados, pulsa con el botón derecho y elige «Dejar solo en la nube (OneDrive)…».
  - Hay vista previa y confirmación.
  - Después, en el Explorador, los archivos tienen el icono de nube y siguen abriéndose (se descargan al abrirlos).

## Fase 1: consumo de recursos

- [ ] Abre el Administrador de tareas con PCHealth minimizado.
  - PCHealth gasta prácticamente 0 % de CPU.
- [ ] Con la pestaña **Sensores** delante, los valores se actualizan. Al cambiar a otra pestaña, deja de gastar.
- [ ] Opcional: abre la app con `--ligero si`.
  - Sensores avisa de que está en modo ligero y se actualiza más despacio.

---

## Notas

Apunta aquí lo que falle, con la pestaña, qué hiciste y qué salió. Si puedes, añade una captura.
