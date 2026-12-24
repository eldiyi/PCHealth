using System.Runtime.InteropServices;

namespace PCHealth.Core.Performance;

/// <summary>
/// Trabajo pesado que nadie está esperando (recorrer carpetas en el diagnóstico automático):
/// el hilo baja su prioridad de CPU y de disco para no ralentizar lo que la persona esté usando.
/// Con el equipo en reposo apenas se nota; con el equipo ocupado, cede el paso.
/// </summary>
public static class LowPriority
{
    private const int THREAD_MODE_BACKGROUND_BEGIN = 0x0001_0000;
    private const int THREAD_MODE_BACKGROUND_END = 0x0002_0000;

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetThreadPriority(IntPtr thread, int priority);

    /// <summary>
    /// Ejecuta <paramref name="work"/> en modo de fondo en el hilo actual. Si el hilo ya estaba en ese modo
    /// (trabajo anidado en el mismo hilo), no lo toca: lo devuelve a la normalidad quien lo activó.
    /// </summary>
    public static T Run<T>(Func<T> work)
    {
        var entered = SetThreadPriority(GetCurrentThread(), THREAD_MODE_BACKGROUND_BEGIN);
        _depth++;
        try
        {
            return work();
        }
        finally
        {
            _depth--;
            if (entered) SetThreadPriority(GetCurrentThread(), THREAD_MODE_BACKGROUND_END);
        }
    }

    public static void Run(Action work) => Run(() => { work(); return 0; });

    [ThreadStatic] private static int _depth;

    /// <summary>
    /// El hilo actual está dentro de <see cref="Run{T}"/>. Quien reparte trabajo entre varios hilos
    /// (el escáner de carpetas) lo consulta para que los demás hilos también trabajen en modo de fondo.
    /// </summary>
    public static bool IsActive => _depth > 0;
}
