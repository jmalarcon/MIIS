using System;

namespace MIISHandler.Runtime
{
    /// <summary>
    /// Ambient accessor for the active <see cref="IMIISRuntimeContext"/>.
    /// Defaults transparently to <see cref="HttpMIISRuntimeContext"/> in IIS mode;
    /// CLI builds and unit tests install a <see cref="StaticMIISRuntimeContext"/> via <see cref="Use"/>.
    /// </summary>
    public static class MIISRuntimeContext
    {
        // [ThreadStatic] is used instead of AsyncLocal<T> because MIISHandler targets .NET Framework 4.5
        // (AsyncLocal<T> was introduced in .NET 4.6) and the MIIS rendering pipeline is strictly synchronous.
        [ThreadStatic]
        private static IMIISRuntimeContext _override;

        /// <summary>Gets the active runtime context for the current thread (defaults to IIS mode).</summary>
        public static IMIISRuntimeContext Current => _override ?? HttpMIISRuntimeContext.Instance;

        /// <summary>Returns <c>true</c> if a non-default runtime context override is active on the current thread.</summary>
        public static bool HasOverride => _override != null;

        /// <summary>
        /// Installs <paramref name="context"/> as the ambient runtime context on the current thread
        /// until the returned scope is disposed, supporting nested overrides.
        /// </summary>
        /// <param name="context">Runtime context to activate.</param>
        /// <returns>An <see cref="IDisposable"/> scope that restores the previous context on disposal.</returns>
        public static IDisposable Use(IMIISRuntimeContext context)
        {
            if (context == null)
                throw new ArgumentNullException(nameof(context));

            IMIISRuntimeContext previous = _override;
            _override = context;
            return new Scope(previous);
        }

        /// <summary>Restores the previous ambient runtime context when disposed.</summary>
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
