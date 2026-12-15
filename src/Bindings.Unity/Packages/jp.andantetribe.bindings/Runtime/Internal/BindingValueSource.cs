#nullable enable

using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks.Sources;

namespace Bindings.Internal
{
    internal sealed class BindingValueSource : IValueTaskSource
    {
        private static BindingValueSource? s_head;
        private CancellationToken _cancellationToken;
        private CancellationTokenRegistration _registration;

        private ManualResetValueTaskSourceCore<Unit> _core = new()
        {
            RunContinuationsAsynchronously = false
        };

        // A source belongs to either the scheduler queue or the pool, never both.
        public BindingValueSource? Next { get; set; }

        public short Version
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _core.Version;
        }

        private BindingValueSource()
        {
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static BindingValueSource Create()
        {
            if (s_head == null)
            {
                return new BindingValueSource();
            }

            var instance = s_head;
            s_head = instance.Next;
            instance.Next = null;
            return instance;
        }

        public void RegisterCancellation(CancellationToken cancellationToken, Action<object?> callback)
        {
            if (cancellationToken.CanBeCanceled)
            {
                // Unity's CancellationTokenRegistration.Token can throw after the caller disposes its source.
                _cancellationToken = cancellationToken;
                _registration = cancellationToken.UnsafeRegister(callback, this);
            }
        }

        public void Complete()
        {
            // Unregister before resuming a continuation that may immediately reuse this source.
            _registration.Dispose();
            _registration = default;
            var cancellationToken = _cancellationToken;
            _cancellationToken = default;
            if (cancellationToken.IsCancellationRequested)
            {
                _core.SetException(new OperationCanceledException(cancellationToken));
            }
            else
            {
                _core.SetResult(Unit.Default);
            }
        }

        [DebuggerNonUserCode]
        void IValueTaskSource.GetResult(short token)
        {
            try
            {
                _ = _core.GetResult(token);
            }
            finally
            {
                Reset();
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        ValueTaskSourceStatus IValueTaskSource.GetStatus(short token) => _core.GetStatus(token);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void IValueTaskSource.OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
            => _core.OnCompleted(continuation, state, token, flags);

        private void Reset()
        {
            _core.Reset();
            Next = s_head;
            s_head = this;
        }
    }
}