#nullable enable

using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Bindings.Internal
{
    /// <summary>
    /// Resumes queued bindings in order before the canvas renders.
    /// </summary>
    /// <remarks>Both scheduling and cancellation must run on the Unity main thread.</remarks>
#if UNITY_6000_6_OR_NEWER
    [Unity.Scripting.LifecycleManagement.AutoStaticsCleanup]
#endif
    internal static partial class BindingScheduler
    {
        private static BindingValueSource? s_head;
        private static BindingValueSource? s_tail;
        private static bool s_running;

#if UNITY_6000_6_OR_NEWER
        [OnEnteringPlayMode]
#else
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
#endif
        private static void Initialize()
        {
            Canvas.preWillRenderCanvases -= Run;
            Canvas.preWillRenderCanvases += Run;
#if UNITY_EDITOR
            // The Editor can render one last canvas after ExitingPlayMode but before OnExitingPlayMode.
            UnityEditor.EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            UnityEditor.EditorApplication.playModeStateChanged += OnPlayModeStateChanged;

            static void OnPlayModeStateChanged(UnityEditor.PlayModeStateChange state)
            {
                if (state == UnityEditor.PlayModeStateChange.ExitingPlayMode)
                {
                    Shutdown();
                }
            }
#endif
        }

#if UNITY_6000_6_OR_NEWER
        [OnExitingPlayMode]
#endif
        private static void Shutdown() => Canvas.preWillRenderCanvases -= Run;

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

        public static ConfiguredValueTaskAwaitable EnqueueAsync(CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return new ValueTask(Task.FromCanceled(cancellationToken)).ConfigureAwait(false);
            }

            var source = BindingValueSource.Create(cancellationToken, out var token);
            if (s_tail == null)
            {
                s_head = source;
            }
            else
            {
                s_tail.Next = source;
            }
            s_tail = source;

            // Resume inside preWillRenderCanvases instead of posting to Unity's next update.
            return new ValueTask(source, token).ConfigureAwait(false);
        }
    }
}