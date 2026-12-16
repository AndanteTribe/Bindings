#nullable enable

using System;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace Bindings
{
    public static partial class ValueTaskAwaiterExtensions
    {
        public static void CompleteSynchronously(this ValueTaskAwaiter awaiter)
        {
            try
            {
                awaiter.GetResult();
            }
            catch (OperationCanceledException)
            {
                // ignore
            }
            catch (Exception ex)
            {
                if (Debug.isDebugBuild)
                {
                    Debug.LogException(ex);
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void UnsafeOnFaulted(this ValueTaskAwaiter awaiter, Action<Exception> callback)
        {
            awaiter.UnsafeOnCompleted(State.Create(awaiter, callback).Continuation);
        }

#if UNITY_6000_6_OR_NEWER
        [Unity.Scripting.LifecycleManagement.AutoStaticsCleanup]
#endif
        private sealed partial class State
        {
            private static State? s_head;
            private State? _next;

            private ValueTaskAwaiter _awaiter;
            private Action<Exception>? _callback;

            public readonly Action Continuation;

            private State() => Continuation = Complete;

            public static State Create(ValueTaskAwaiter awaiter, Action<Exception> callback)
            {
                if (s_head == null)
                {
                    return new State
                    {
                        _awaiter = awaiter,
                        _callback = callback
                    };
                }

                var instance = s_head;
                s_head = instance._next;
                instance._next = null;
                instance._awaiter = awaiter;
                instance._callback = callback;
                return instance;
            }

            private void Complete()
            {
                try
                {
                    _awaiter.GetResult();
                }
                catch (OperationCanceledException)
                {
                    // ignore
                }
                catch (Exception ex)
                {
                    _callback?.Invoke(ex);
                }
                finally
                {
                    // reset
                    _awaiter = default;
                    _callback = null;
                    _next = s_head;
                    s_head = this;
                }
            }
        }
    }
}