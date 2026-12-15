#nullable enable

using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Bindings.Internal
{
    /// <summary>
    /// Resumes queued bindings in order before the canvas renders.
    /// </summary>
    /// <remarks>Both scheduling and cancellation must run on the Unity main thread.</remarks>
    internal static class BindingScheduler
    {
        private static BindingValueSource? s_head;
        private static BindingValueSource? s_tail;
        private static bool s_running;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Initialize()
        {
            Canvas.preWillRenderCanvases -= Run;
            Canvas.preWillRenderCanvases += Run;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            UnityEditor.EditorApplication.playModeStateChanged += OnPlayModeStateChanged;

            static void OnPlayModeStateChanged(UnityEditor.PlayModeStateChange state)
            {
                if (state == UnityEditor.PlayModeStateChange.ExitingPlayMode)
                {
                    Canvas.preWillRenderCanvases -= Run;
                }
            }
#endif
        }

        private static void Run()
        {
            if (s_head == null || s_running)
            {
                return;
            }

            // Detach this batch before an inline continuation can enqueue more work.
            var current = s_head;
            s_head = s_tail = null;
            s_running = true;
            try
            {
                while (current != null)
                {
                    var source = current;
                    current = source.Next;
                    source.Next = null;
                    source.Complete();
                }
            }
            finally
            {
                s_running = false;
            }
        }

        public static ValueTask EnqueueAsync(CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return new ValueTask(Task.FromCanceled(cancellationToken));
            }

            var source = BindingValueSource.Create();
            if (s_tail == null)
            {
                s_head = source;
            }
            else
            {
                s_tail.Next = source;
            }
            s_tail = source;

            source.RegisterCancellation(cancellationToken, static state =>
            {
                var source = (BindingValueSource)state!;
                BindingValueSource? previous = null;
                var current = s_head;
                while (current != source)
                {
                    if (current == null)
                    {
                        // Run owns the detached batch and observes cancellation in Complete.
                        return;
                    }
                    previous = current;
                    current = current.Next;
                }

                if (previous == null)
                {
                    s_head = source.Next;
                }
                else
                {
                    previous.Next = source.Next;
                }
                if (s_tail == source)
                {
                    s_tail = previous;
                }
                source.Next = null;
                source.Complete();
            });

            return new ValueTask(source, source.Version);
        }
    }
}