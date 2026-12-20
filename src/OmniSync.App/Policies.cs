namespace OmniSync.App;

/// <summary>Los textos de uso, privacidad y términos: aquí se explica cómo funciona OmniSync por dentro.</summary>
internal static class Policies
{
    public static (string Title, string Text) Get(string key) => key switch
    {
        "use" => ("Política de uso", Use),
        "privacy" => ("Privacidad", Privacy),
        _ => ("Términos y condiciones", Terms),
    };

    private const string Use = """
        Qué hace OmniSync
        Mantiene las carpetas que elijas iguales en este equipo y en la nube de tu organización. Lo que cambias aquí aparece en tus otros equipos, y al revés.

        Dónde queda tu información
        Todo se guarda dentro de una carpeta con tu nombre en la cuenta de almacenamiento compartida. Nada fuera de esa carpeta se lee, se cambia ni se borra.

        Carpetas compartidas
        Puedes compartir una carpeta con otras personas de tu cuenta. Quien la crea decide quién tiene acceso y puede cambiarlo cuando quiera; cada persona con acceso puede sincronizarla, cambiar sus archivos y restaurar lo que se borre. Quien se sale de una carpeta compartida deja de verla, y sus archivos ya descargados se quedan en su equipo.

        Cuando borras algo
        El archivo no desaparece al instante: se aparta en una papelera propia de OmniSync, que verás en la vista Papelera, y allí se conserva 30 días. Desde esa vista puedes restaurarlo cuando quieras. Si ya existe un archivo con su nombre, el restaurado recibe «(restaurado)» y el que tenías no se toca.

        Borrar definitivamente
        Si vacías la papelera, o pasan los 30 días, lo borrado deja de estar disponible para ti. Aun así, quien administra la cuenta de almacenamiento puede recuperarlo solo durante los 30 días siguientes a ese borrado definitivo; pasado ese plazo ya no se puede recuperar. Por eso conviene borrar definitivamente solo cuando estés seguro.

        Espacio
        Lo que está en la papelera sigue ocupando espacio de la cuenta hasta que se borra definitivamente y pasa su plazo.

        Mientras no hay conexión
        OmniSync no borra nada por no poder leer la nube: ante la duda, espera y avisa.
        """;

    private const string Privacy = """
        Quién puede ver tus archivos
        Tus archivos viven en la cuenta de almacenamiento compartida de la organización. Quien administra esa cuenta puede ver todas las carpetas que contiene, incluida la tuya.

        Carpetas compartidas
        Quien tiene acceso a una carpeta compartida la ve entera, con todo lo que contiene y con lo que se borre de ella. Quién tiene acceso lo controla la aplicación, igual que la contraseña: quien administra la cuenta de almacenamiento ve todas las carpetas compartidas, tengas acceso o no.

        La contraseña de tu carpeta
        Sirve para que, en un equipo, no pueda elegirse tu nombre sin conocerla. Es un candado de la aplicación, no un cifrado: no impide que el administrador de la cuenta vea tus archivos. De la contraseña solo se guarda una huella, nunca la contraseña en sí.

        Qué guarda este equipo
        La configuración de OmniSync, el registro de lo sincronizado y la lista de lo que borraste. Al cerrar sesión se elimina la configuración de la cuenta.

        Qué no hace
        OmniSync no envía tus datos a nadie más que a la nube de la organización y no incluye publicidad ni seguimiento.
        """;

    private const string Terms = """
        Uso
        OmniSync se ofrece para sincronizar tus propios archivos de trabajo con la cuenta de la organización. Eres responsable de lo que guardas en ella.

        Copias y recuperación
        La papelera de OmniSync conserva lo borrado 30 días. Después del borrado definitivo, solo el administrador puede recuperarlo, y únicamente durante otros 30 días. OmniSync no garantiza la recuperación pasado ese plazo.

        Límites
        El espacio depende de la cuenta de almacenamiento. Si se llena, la sincronización se detiene y avisa; no se borra nada para hacer sitio.

        Cambios
        Estos textos pueden actualizarse con nuevas versiones de la aplicación.
        """;
}
