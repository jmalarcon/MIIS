using System;

namespace MIISHandler.Runtime
{
    /// <summary>
    /// Ambient accessor for the active MIIS runtime context.
    /// Defaults to HttpMIISRuntimeContext in IIS mode; CLI and tests install a StaticMIISRuntimeContext via Use().
    /// </summary>
    public static class MIISRuntimeContext
    {
        [ThreadStatic]
        private static IMIISRuntimeContext _override;

        public static IMIISRuntimeContext Current => _override ?? HttpMIISRuntimeContext.Instance;

        public static bool HasOverride => _override != null;

        public static IDisposable Use(IMIISRuntimeContext context)
        {
            if (context == null)
                throw new ArgumentNullException(nameof(context));

            IMIISRuntimeContext previous = _override;
            _override = context;
            return new Scope(previous);
        }

        private sealed class Scope : IDisposable
        {
            private readonly IMIISRuntimeContext _previous;
            private bool _disposed;

            public Scope(IMIISRuntimeContext previous)
            {
                _previous = previous;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                _override = _previous;
            }
        }
    }
}
