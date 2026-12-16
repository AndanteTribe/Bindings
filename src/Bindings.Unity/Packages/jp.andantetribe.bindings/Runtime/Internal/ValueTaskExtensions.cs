#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Bindings.Internal
{
    internal static class ValueTaskExtensions
    {
#if UNITY_6000_6_OR_NEWER
        [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
#endif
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
    }
}