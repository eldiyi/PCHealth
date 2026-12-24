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

## Fase 7: accesibilidad

### Solo con el teclado
- [ ] Sin tocar el ratón, pulsa Tab varias veces: un marco de color enseña siempre dónde estás (pestañas, botones, enlaces, casillas).
- [ ] Ctrl + 1 a Ctrl + 7 cambian de pestaña (también con el teclado numérico). Ctrl + , abre Ajustes. F5 vuelve a revisar el equipo.
- [ ] Con Espacio se pulsa el botón o se marca la casilla en la que estás.

### Narrador
- [ ] Activa el Narrador (Ctrl + Windows + Enter) y recorre la ventana con Tab: los botones de solo icono (engranaje, abrir carpeta), las listas de Ajustes y las casillas dicen qué son.
- [ ] Pulsa «Volver a analizar» en Diagnóstico o analiza un disco en Espacio: el Narrador lee solo el mensaje de estado cuando cambia, sin tener que ir a él.
- [ ] Apaga el Narrador con Ctrl + Windows + Enter.

### Alto contraste
- [ ] Con PCHealth abierta, ve a Configuración › Accesibilidad › Temas de contraste y elige «Acuático»: la ventana cambia al momento a fondo negro con texto blanco y enlaces de color. Se lee todo y se ve el marco del teclado.
- [ ] Prueba también «Desierto» (contraste claro). Vuelve a «Ninguno»: PCHealth vuelve a su tema normal sin cerrarla.
- [ ] En Ajustes › Apariencia, con el contraste activado aparece una nota que lo explica.

### Tamaño del texto
- [ ] En Ajustes › Apariencia, cambia «Tamaño del texto» a Grande y a Muy grande: todo crece al momento y nada se corta (prueba Resumen, Diagnóstico y Espacio en disco).
- [ ] Déjalo en «Como Windows» y cambia Configuración › Accesibilidad › Tamaño del texto a 130 %: PCHealth crece igual sin reiniciarla. La nota de Ajustes dice el porcentaje de Windows. Vuelve a dejarlo como estaba.

---

## Fase 6: bandeja y ajustes

### Pantalla de ajustes
- [ ] Pulsa el engranaje de arriba a la derecha: se abre Ajustes. También desde el icono de la bandeja (clic derecho, «Ajustes»).
- [ ] Cambia el **Tema** a Claro y a Oscuro: la ventana cambia al momento. Cierra y abre: se mantiene el elegido.
- [ ] Cambia el **Modo ligero** a Activado, cierra y abre: Sensores avisa de que está en modo ligero. Vuelve a dejarlo en Automático.

### Arrancar con Windows
- [ ] Marca «Abrir PCHealth en la bandeja al iniciar Windows» y reinicia el equipo.
  - Al entrar en Windows no se abre ninguna ventana, pero el icono de PCHealth está en la bandeja (quizá dentro de la flechita «^»).
  - Pasados un par de minutos, al poner el ratón encima del icono sale la puntuación.
  - Clic en el icono: se abre la ventana con el resumen ya hecho.
- [ ] Desmárcalo y reinicia: ya no arranca sola.
- [ ] Si usas la versión portable: con la casilla marcada, mueve la carpeta de PCHealth a otro sitio, ábrela una vez y reinicia. Debe seguir arrancando.

### Seguir en la bandeja al cerrar
- [ ] Marca «Seguir en la bandeja en vez de cerrarse» y cierra la ventana con la cruz.
  - La ventana desaparece pero el icono sigue. La primera vez sale una notificación que explica cómo cerrarla del todo.
  - La segunda vez ya no sale la notificación.
- [ ] Clic derecho en el icono, «Salir»: se cierra del todo (el icono desaparece).
- [ ] Con la casilla desmarcada, la cruz cierra la aplicación como siempre.

### Solo una abierta
- [ ] Con PCHealth abierto (o escondido en la bandeja), ábrelo otra vez desde el menú Inicio: no aparece un segundo icono, se enseña la ventana que ya estaba.

### Instalar el servicio desde la app
Solo con el instalador `.msi` o compilando el proyecto entero (la versión portable no trae el servicio: Ajustes lo explica).
- [ ] Si el servicio no está instalado: activa el Modo de acciones, ve a Ajustes y pulsa «Instalar el servicio».
  - Sale la vista previa, confirmas y Windows pide permiso de administrador.
  - Al aceptar, el estado pasa a «En marcha». Si dices que no, el mensaje dice que no se ha cambiado nada.
- [ ] Si está instalado pero parado, el botón dice «Ponerlo en marcha» y funciona igual.
- [ ] En el registro de acciones aparece la instalación.

---

## Fase 5: más cómoda

### Bienvenida del primer arranque
- [ ] Para verla sin perder tus ajustes, abre la app con otro archivo de ajustes:

```powershell
$env:PCHEALTH_SETTINGS = "$env:TEMP\pchealth-prueba.json"; .\src\PCHealth.App\bin\Debug\net10.0-windows\PCHealth.App.exe
```

  - Arriba del **Resumen** aparece «Te damos la bienvenida a PCHealth» con tres frases y «Entendido».
  - Esa ventana de PowerShell sigue usando los ajustes de prueba: ciérrala al acabar.
- [ ] Pulsa «Entendido»: la tarjeta desaparece.
- [ ] Cierra la app y ábrela otra vez con la misma orden: la tarjeta ya no sale.

### Estado en pocas frases
- [ ] En **Resumen**, bajo la barra de la nota, una o dos frases dicen cómo está el equipo y cuántas cosas lo mejorarían.
  - Si alguna tarjeta está en naranja o rojo, la frase la nombra («Conviene mirar…»).
- [ ] «Revisar de nuevo» (bajo los avisos) repite el diagnóstico y la nota se actualiza.

### Bandeja
- [ ] En el menú del icono de la bandeja, bajo la puntuación, sale «Disco más caliente: N °C».
  - Coincide con la tarjeta Temperatura del Resumen. Si el equipo no da temperatura, la línea no sale.

### Qué ha crecido
- [ ] En **Espacio en disco**, analiza una carpeta (por ejemplo, Descargas).
  - La primera vez no sale nada nuevo.
- [ ] Copia dentro un archivo grande (más de 300 MB) y vuelve a pulsar «Analizar».
  - Sale una franja «Desde el último análisis (hoy) hay … más ocupados. Lo que más ha crecido: …» con la carpeta donde lo copiaste.
- [ ] Borra el archivo y analiza otra vez: dice que hay … menos ocupados.
- [ ] Analizar otra carpeta o unidad no mezcla los datos: cada una se compara con su propio análisis anterior.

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
