#nullable enable

using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks.Sources;

namespace Bindings.Internal
{
#if UNITY_6000_6_OR_NEWER
    [Unity.Scripting.LifecycleManagement.AutoStaticsCleanup]
#endif
    internal sealed partial class AttachExternalCancellationSource : IValueTaskSource
    {
        private static AttachExternalCancellationSource? s_head;
        private AttachExternalCancellationSource? _next;

        private readonly Action _continuation;
        private ManualResetValueTaskSourceCore<Unit> _core;
        private ValueTaskAwaiter _awaiter;
        private CancellationToken _cancellationToken;
        private CancellationTokenRegistration _registration;
        private ValueTaskSourceState _state;

        private AttachExternalCancellationSource() => _continuation = Complete;

        public static AttachExternalCancellationSource Create(ValueTaskAwaiter awaiter, CancellationToken cancellationToken, out short token)
        {
            var source = s_head ?? new AttachExternalCancellationSource();
            s_head = source._next;
            source._next = null;

            source._awaiter = awaiter;
            source._cancellationToken = cancellationToken;
            source._registration = cancellationToken.UnsafeRegister(static state => ((AttachExternalCancellationSource)state!).Cancel(), source);
            awaiter.UnsafeOnCompleted(source._continuation);
            token = source._core.Version;
            return source;
        }

        private void Cancel()
        {
            _state |= ValueTaskSourceState.Canceled;
            var token = _cancellationToken;
            _cancellationToken = default;
            _registration = default;
            _core.SetException(new OperationCanceledException(token));
        }

        private void Complete()
        {
            _registration.Dispose();
            _registration = default;

            // Always consume the original operation, even if the caller stopped waiting.
            Exception? error = null;
            try
            {
                _awaiter.GetResult();
            }
            catch (Exception ex)
            {
                error = ex;
            }
            _awaiter = default;

            if (!_state.HasFlags(ValueTaskSourceState.Canceled))
            {
                // Another cancellation callback can complete the operation before ours runs.
                if (_cancellationToken.IsCancellationRequested)
                {
                    Cancel();
                }
                else if (error == null)
                {
                    _core.SetResult(default);
                }
                else
                {
                    _core.SetException(error);
                }
            }
            _cancellationToken = default;
            Release(ValueTaskSourceState.Completed);
        }

        void IValueTaskSource.GetResult(short token)
        {
            try
            {
                _ = _core.GetResult(token);
            }
            finally
            {
                _core.Reset();
                Release(ValueTaskSourceState.Consumed);
            }
        }

        ValueTaskSourceStatus IValueTaskSource.GetStatus(short token) => _core.GetStatus(token);

        void IValueTaskSource.OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
            => _core.OnCompleted(continuation, state, token, flags);

        private void Release(ValueTaskSourceState flag)
        {
            // The original continuation and the caller's GetResult can run in either order.
            _state |= flag;
            if (_state.HasFlags(ValueTaskSourceState.Released))
            {
                _state = ValueTaskSourceState.None;
                _next = s_head;
                s_head = this;
            }
        }
    }
}