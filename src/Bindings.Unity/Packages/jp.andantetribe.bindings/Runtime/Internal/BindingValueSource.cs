#nullable enable

using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks.Sources;

namespace Bindings.Internal
{
#if UNITY_6000_6_OR_NEWER
    [Unity.Scripting.LifecycleManagement.AutoStaticsCleanup]
#endif
    internal sealed partial class BindingValueSource : IValueTaskSource
    {
        private static BindingValueSource? s_head;
        private CancellationToken _cancellationToken;
        private CancellationTokenRegistration _registration;
        private ValueTaskSourceState _state;

        private ManualResetValueTaskSourceCore<Unit> _core = new()
        {
            RunContinuationsAsynchronously = false
        };

        // A source belongs to either the scheduler queue or the pool, never both.
        public BindingValueSource? Next { get; set; }

        private BindingValueSource()
        {
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static BindingValueSource Create(CancellationToken cancellationToken, out short token)
        {
            var source = s_head ?? new BindingValueSource();
            s_head = source.Next;
            source.Next = null;
            if (cancellationToken.CanBeCanceled)
            {
                // Unity's CancellationTokenRegistration.Token can throw after the caller disposes its source.
                source._cancellationToken = cancellationToken;
                source._registration = cancellationToken.UnsafeRegister(static state => ((BindingValueSource)state!).Cancel(), source);
            }
            token = source._core.Version;
            return source;
        }

        private void Cancel()
        {
            _state |= ValueTaskSourceState.Canceled;
            _core.SetException(new OperationCanceledException(_cancellationToken));
        }

        public void Complete()
        {
            _registration.Dispose();
            _registration = default;
            if (!_state.HasFlags(ValueTaskSourceState.Canceled))
            {
                // Another cancellation callback can trigger completion before ours runs.
                if (_cancellationToken.IsCancellationRequested)
                {
                    Cancel();
                }
                else
                {
                    _core.SetResult(Unit.Default);
                }
            }
            _cancellationToken = default;
            Release(ValueTaskSourceState.Completed);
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
                Release(ValueTaskSourceState.Consumed);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        ValueTaskSourceStatus IValueTaskSource.GetStatus(short token) => _core.GetStatus(token);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void IValueTaskSource.OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
            => _core.OnCompleted(continuation, state, token, flags);

        private void Release(ValueTaskSourceState flag)
        {
            // Cancellation can resume the caller while the queue still owns Next.
            _state |= flag;
            if (_state.HasFlags(ValueTaskSourceState.Released))
            {
                _state = ValueTaskSourceState.None;
                _core.Reset();
                Next = s_head;
                s_head = this;
            }
        }
    }
}