#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
#if UNITY_6000_6_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace Bindings.Internal
{
    internal static partial class CancellationTokenSourcePool
    {
#if UNITY_6000_6_OR_NEWER
        [NoAutoStaticsCleanup] // Dispose pooled sources before dropping their references.
#endif
        private static readonly Stack<CancellationTokenSource> s_pool = new();

#if UNITY_6000_6_OR_NEWER
        [OnExitingPlayMode]
        [ExcludeFromCodeCoverage]
        private static void DisposePooledSources()
        {
            while (s_pool.TryPop(out var source))
            {
                source.Dispose();
            }
        }
#endif

        public static PoolScope Rent(CancellationToken cancellationToken1, CancellationToken cancellationToken2, out CancellationTokenSource result)
        {
            var source = s_pool.TryPop(out var pooled) ? pooled : new CancellationTokenSource();
            CancellationTokenRegistration registration1 = default;
            CancellationTokenRegistration registration2 = default;
            try
            {
                var cancel = new Action<object?>(static state => ((CancellationTokenSource)state!).Cancel());
                if (cancellationToken1.CanBeCanceled)
                {
                    registration1 = cancellationToken1.UnsafeRegister(cancel, source);
                }
                if (cancellationToken2.CanBeCanceled)
                {
                    registration2 = cancellationToken2.UnsafeRegister(cancel, source);
                }
                result = source;
                return new PoolScope(source, registration1, registration2);
            }
            catch
            {
                registration1.Dispose();
                registration2.Dispose();
                Return(source);
                throw;
            }
        }

        public static void Return(CancellationTokenSource cts)
        {
            if (cts.IsCancellationRequested)
            {
                cts.Dispose();
                return;
            }
            s_pool.Push(cts);
        }

        public readonly struct PoolScope : IDisposable
        {
            private readonly CancellationTokenSource _source;
            private readonly CancellationTokenRegistration _registration1;
            private readonly CancellationTokenRegistration _registration2;

            internal PoolScope(CancellationTokenSource source, CancellationTokenRegistration registration1, CancellationTokenRegistration registration2)
            {
                _source = source;
                _registration1 = registration1;
                _registration2 = registration2;
            }

            void IDisposable.Dispose()
            {
                _registration1.Dispose();
                _registration2.Dispose();
                Return(_source);
            }
        }
    }
}