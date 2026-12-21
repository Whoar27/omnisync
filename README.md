<div align="center">
  <img src="docs/assets/logo.png" alt="OmniSync" width="120" height="120" />
  <h1>OmniSync</h1>
  <p><strong>Sincroniza las carpetas de Windows de varias personas en un mismo almacenamiento de OneDrive, sin perder nunca un archivo.</strong></p>

  <p>
    <a href="https://github.com/Whoar27/omnisync/releases/latest"><img alt="Última versión" src="https://img.shields.io/github/v/release/Whoar27/omnisync?include_prereleases&label=versi%C3%B3n&color=0f62fe&style=for-the-badge" /></a>
    <img alt="Windows 10 y 11" src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?style=for-the-badge&logo=windows11&logoColor=white" />
    <img alt="Licencia" src="https://img.shields.io/badge/licencia-MIT-2ea44f?style=for-the-badge" />
  </p>

  <p>
    <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4?style=flat-square&logo=dotnet&logoColor=white" />
    <img alt="C#" src="https://img.shields.io/badge/C%23-14-239120?style=flat-square&logo=csharp&logoColor=white" />
    <img alt="WPF" src="https://img.shields.io/badge/WPF-interfaz-0078D4?style=flat-square&logo=windows&logoColor=white" />
    <img alt="SQLite" src="https://img.shields.io/badge/SQLite-estado%20local-003B57?style=flat-square&logo=sqlite&logoColor=white" />
    <img alt="Microsoft Graph" src="https://img.shields.io/badge/Microsoft%20Graph-OneDrive-0078D4?style=flat-square&logo=microsoftonedrive&logoColor=white" />
    <img alt="Velopack" src="https://img.shields.io/badge/Velopack-instalador-ff6b35?style=flat-square" />
    <img alt="xUnit" src="https://img.shields.io/badge/xUnit-%2B200%20pruebas-5E5E5E?style=flat-square" />
  </p>

  <p>
    <a href="https://github.com/Whoar27/omnisync/releases/latest"><strong>⬇️ Descargar el instalador</strong></a>
    &nbsp;·&nbsp;
    <a href="docs/PRODUCTO.md">Producto</a>
    &nbsp;·&nbsp;
    <a href="docs/SINCRONIZACION.md">Sincronización segura</a>
    &nbsp;·&nbsp;
    <a href="docs/ARQUITECTURA.md">Arquitectura</a>
  </p>
</div>

---

**OmniSync** se instala en cada PC y trabaja como OneDrive: en segundo plano, desde la bandeja del sistema, manteniendo iguales tus carpetas y la nube. Su idea es sencilla: **varias personas comparten una misma cuenta de almacenamiento, y cada una sincroniza lo suyo** (sus carpetas de Windows y cualquier otra que elija) sin moverlas de sitio. Y sobre todo lo demás, una regla: **no perder información del usuario**.

<div align="center">
  <img src="docs/capturas/estado.png" alt="Pantalla de estado de OmniSync" width="760" />
</div>

## ✨ Características

- 🔄 **Sincronización en los dos sentidos.** Lo que cambias aquí aparece en la nube y en tus otros equipos, y al revés.
- 📁 **Tus carpetas, donde están.** Protege Escritorio, Documentos, Imágenes, Música y Vídeos, y cualquier otra carpeta, sin moverla.
- 👥 **Una persona, un espacio.** Cada persona tiene su carpeta en la nube y, si quiere, una contraseña propia.
- 🤝 **Carpetas compartidas.** Quien crea una carpeta decide con qué personas de la cuenta la comparte; todas pueden editarla.
- 🗑️ **Papelera de 30 días.** Lo que borras no desaparece: se aparta y se puede restaurar, también desde otro equipo.
- ⚔️ **Sin pisarte nunca.** Si un archivo cambia en dos sitios a la vez, se conservan las dos versiones.
- 📦 **Archivos grandes.** Se suben por bloques y se reanudan si se corta la conexión.
- 🔍 **Comprobación de contenido.** Cada archivo se verifica con la huella nativa de OneDrive (QuickXorHash) para que nada llegue dañado.
- 🔔 **Siempre a la vista.** Icono en la bandeja con lo que está al día, lo que se está sincronizando y lo que necesita tu atención.
- 🌗 **Modo claro, oscuro y automático.**
- 🔁 **Se actualiza sola**, cuando no hay nada sincronizándose.

## 🖼️ Así se ve

<table>
  <tr>
    <td align="center"><img src="docs/capturas/carpetas.png" alt="Carpetas" width="400" /><br /><sub><b>Carpetas</b> sincronizadas</sub></td>
    <td align="center"><img src="docs/capturas/papelera.png" alt="Papelera" width="400" /><br /><sub><b>Papelera</b>: restaura lo que borraste</sub></td>
  </tr>
  <tr>
    <td align="center"><img src="docs/capturas/estado-oscuro.png" alt="Modo oscuro" width="400" /><br /><sub><b>Modo oscuro</b></sub></td>
    <td align="center"><img src="docs/capturas/archivos.png" alt="Archivos" width="400" /><br /><sub><b>Archivos</b> de todas tus carpetas</sub></td>
  </tr>
  <tr>
    <td align="center"><img src="docs/capturas/bandeja.png" alt="Bandeja del sistema" width="240" /><br /><sub><b>Bandeja</b> del sistema</sub></td>
    <td align="center"><img src="docs/capturas/configuracion.png" alt="Configuración" width="400" /><br /><sub><b>Configuración</b></sub></td>
  </tr>
</table>

<sub>Capturas con datos de ejemplo.</sub>

## 🛡️ Cómo cuida tus archivos

| Si ocurre… | OmniSync… |
|---|---|
| Borras un archivo | Lo aparta en una papelera de 30 días, restaurable desde la aplicación |
| Un archivo cambia en dos sitios a la vez | Conserva las dos versiones y te avisa |
| Se va la luz o cancelas a mitad | No deja archivos a medias: todo se anota en un diario y se reanuda |
| Falla la lectura de una carpeta o de la nube | No lo toma por un borrado: espera |
| Se borran muchos archivos de golpe | Se detiene y te pide confirmación |
| Un archivo cambió desde que se planificó la copia | No lo sobrescribe: vuelve a decidir |

Las reglas completas están en [`docs/SINCRONIZACION.md`](docs/SINCRONIZACION.md).

## 🚀 Instalación

1. Descarga `OmniSyncApp-vX.X.X-Setup.exe` desde [**Releases**](https://github.com/Whoar27/omnisync/releases/latest).
2. Ejecútalo. Se instala solo, **sin permisos de administrador**, y se abre al terminar.
3. Inicia sesión con la cuenta de Microsoft del almacenamiento, elige tu nombre (o crea tu persona con una contraseña) y marca las carpetas que quieres sincronizar.

**Requisitos:** Windows 10 u 11 de 64 bits y una cuenta de Microsoft con OneDrive.

> Mientras no esté firmado digitalmente, Windows SmartScreen puede mostrar un aviso la primera vez. Pulsa «Más información» → «Ejecutar de todas formas».

## 🧱 Cómo está hecho

```mermaid
flowchart LR
    App["<b>OmniSync.App</b><br/>WPF y bandeja"] --> Infra["<b>OmniSync.Infrastructure</b><br/>SQLite · archivos · Microsoft Graph · MSAL"]
    Infra --> Core["<b>OmniSync.Core</b><br/>reglas y decisiones puras"]
    App --> Core
```

- **`OmniSync.Core`** decide qué hay que hacer (planificador de tres vías, reglas de papelera, candados), sin tocar disco, red ni base de datos. Por eso se puede probar a fondo.
- **`OmniSync.Infrastructure`** ejecuta esas decisiones con un diario, de modo que un corte en cualquier punto se recupera: SQLite, sistema de archivos, Microsoft Graph y autenticación.
- **`OmniSync.App`** es la interfaz WPF y la bandeja del sistema.

## 🛠️ Para desarrolladores

Hecha en **C# con .NET 10 y WPF**. Necesitas el SDK de .NET 10.

```powershell
dotnet build OmniSync.slnx
dotnet test OmniSync.slnx
```

**Identificador de la aplicación de Microsoft.** Registra una aplicación en Microsoft Entra (cuentas personales) y crea `src/OmniSync.App/omnisync.json`, que no se sube al repositorio:

```json
{
  "ClientId": "el-identificador-de-tu-aplicacion",
  "RedirectUri": "http://localhost:8080"
}
```

**Dos instancias en el mismo PC**, cada una con sus propios datos, para probar varias personas o equipos:

```powershell
dotnet run --project src/OmniSync.App -- --perfil 1
dotnet run --project src/OmniSync.App -- --perfil 2
```

**Instalador.** Con `dotnet tool install -g vpk --version 1.2.161`:

```powershell
powershell -File tools\empaquetar.ps1 -Version 2.0.0
```

Genera `dist\instalador\OmniSyncApp-v2.0.0-Setup.exe` y los archivos de actualización. Si añades la clave `updates` a `omnisync.json`, la aplicación busca ahí las versiones nuevas.

### Documentación

[Producto](docs/PRODUCTO.md) · [Sincronización segura](docs/SINCRONIZACION.md) · [Arquitectura](docs/ARQUITECTURA.md) · [Decisiones](docs/DECISIONES.md) · [Plan](docs/PLAN.md) · [Tareas](docs/TAREAS.md)

## ⚠️ Aviso legal

**OmniSync no es un producto oficial de Microsoft Corporation.** Es una herramienta independiente, sin relación, patrocinio ni certificación de Microsoft. Los nombres «OneDrive» y «Microsoft Graph» se usan solo de forma descriptiva y están sujetos a los términos de servicio de Microsoft.

El autor, como indica la licencia, **no se hace responsable de pérdidas de información**, corrupción de datos o suspensión de cuentas. **Mantén copias de seguridad independientes de tu información.**

## 📄 Licencia

Software libre y de código abierto bajo la [licencia MIT](LICENSE): puedes usarlo, copiarlo, modificarlo y distribuirlo libremente, sin coste.
