#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Bindings.Internal
{
    internal static class ValueTaskExtensions
    {
        private static readonly Action<Exception> s_logException = LogException;

        public static ValueTask AttachExternalCancellation(this ValueTask task, CancellationToken cancellationToken)
        {
            if (!cancellationToken.CanBeCanceled)
            {
                return task;
            }

            var awaiter = task.GetAwaiter();
            if (cancellationToken.IsCancellationRequested)
            {
                // Consume the original operation even when cancellation wins before attachment.
                if (awaiter.IsCompleted)
                {
                    try
                    {
                        awaiter.GetResult();
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex)
                    {
                        LogException(ex);
                    }
                }
                else
                {
                    awaiter.UnsafeOnFaulted(s_logException);
                }
                return new ValueTask(Task.FromCanceled(cancellationToken));
            }

            if (awaiter.IsCompleted)
            {
                return task;
            }

            return new ValueTask(AttachExternalCancellationSource.Create(awaiter, cancellationToken, out var token), token);
        }

        private static void LogException(Exception exception)
        {
            if (Debug.isDebugBuild)
            {
                Debug.LogException(exception);
            }
        }

        public static async ValueTask AwaitAllAsync(this Memory<ValueTask> tasks, Exception? priorError)
        {
            List<Exception>? errors = null;
            for (var i = 0; i < tasks.Length; i++)
            {
                try
                {
                    await tasks.Span[i];
                }
                catch (Exception ex)
                {
                    if (priorError == null)
                    {
                        priorError = ex;
                    }
                    else
                    {
                        (errors ??= new List<Exception> { priorError }).Add(ex);
                    }
                }
            }

            if (errors != null && !errors.TrueForAll(static error => error is OperationCanceledException))
            {
                throw new AggregateException(errors);
            }
            if (priorError != null)
            {
                ExceptionDispatchInfo.Capture(priorError).Throw();
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        [System.Diagnostics.DebuggerNonUserCode]
        public static void Forget(this ValueTask task)
        {
            var awaiter = task.GetAwaiter();
            if (awaiter.IsCompleted)
            {
                CompleteSynchronously(awaiter);
            }
            else
            {
                RegisterContinuation(awaiter);
            }

            // Keep consumption protected even when a custom source reports success but throws in GetResult.
            static void CompleteSynchronously(ValueTaskAwaiter awaiter)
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

            static void RegisterContinuation(ValueTaskAwaiter awaiter)
                => awaiter.UnsafeOnCompleted(State.Create(awaiter).Continuation);
        }

        private sealed class State
        {
            private static State? s_head;
            private State? _next;

            private ValueTaskAwaiter _awaiter;

            public readonly Action Continuation;

            private State() => Continuation = Complete;

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public static State Create(ValueTaskAwaiter awaiter)
            {
                if (s_head == null)
                {
                    return new State
                    {
                        _awaiter = awaiter
                    };
                }

                var instance = s_head;
                s_head = instance._next;
                instance._next = null;
                instance._awaiter = awaiter;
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
                    if (Debug.isDebugBuild)
                    {
                        Debug.LogException(ex);
                    }
                }
                finally
                {
                    // reset
                    _awaiter = default;
                    _next = s_head;
                    s_head = this;
                }
            }
        }
    }
}