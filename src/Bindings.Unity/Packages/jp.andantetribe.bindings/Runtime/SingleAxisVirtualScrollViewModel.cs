#nullable enable

using System;
using System.Runtime.CompilerServices;
using UnityEngine;
#if ENABLE_VCONTAINER
using System.Collections.Generic;
using VContainer;
#endif

namespace Bindings
{
    /// <summary>
    /// Provides item publishers and scroll position requests for a single-axis virtual scroll view.
    /// </summary>
#if ENABLE_VCONTAINER
    [InjectIgnore]
#endif
    public sealed class SingleAxisVirtualScrollViewModel : IViewModel
    {
#if UNITY_6000_6_OR_NEWER
        [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
#endif
        private static readonly Action<Exception> s_logPublishException = LogPublishException;

        internal readonly ReadOnlyMemory<ScrollItemMvvmPublisher> _publishers;
        internal float _scrollRatio;
        private readonly IMvvmPublisher _publisher;

        /// <summary>
        /// Creates a ViewModel with the supplied item publishers and scroll message publisher.
        /// </summary>
        /// <param name="publishers">The item publishers in display order.</param>
        /// <param name="publisher">The publisher that routes scroll requests to the view.</param>
        public SingleAxisVirtualScrollViewModel(
            ReadOnlyMemory<ScrollItemMvvmPublisher> publishers, IMvvmPublisher publisher)
        {
            _publisher = publisher;
            _publishers = publishers;
        }

        /// <summary>
        /// Gets the current scroll ratio reported by the view or requests a new position, clamped to zero to one.
        /// Zero represents the top or left edge; one represents the bottom or right edge.
        /// </summary>
        /// <remarks>Before a view is bound, this value holds the last requested position.</remarks>
        /// <exception cref="ArgumentOutOfRangeException">The assigned value is <see cref="float.NaN"/>.</exception>
        public float ScrollRatio
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _scrollRatio;
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            set
            {
                if (float.IsNaN(value))
                {
                    ThrowNaN();
                }

                _scrollRatio = Math.Clamp(value, 0, 1);
                Publish(new ScrollToRatioMessage(_scrollRatio));

                static void ThrowNaN() => throw new ArgumentOutOfRangeException(nameof(value));
            }
        }

        private void Publish<T>(T message)
        {
            var awaiter = _publisher.PublishAsync(message).GetAwaiter();
            if (awaiter.IsCompleted)
            {
                awaiter.CompleteSynchronously();
            }
            else
            {
                awaiter.UnsafeOnFaulted(s_logPublishException);
            }
        }

        private static void LogPublishException(Exception exception)
        {
            if (Debug.isDebugBuild)
            {
                Debug.LogException(exception);
            }
        }

        internal readonly struct ScrollToRatioMessage
        {
            public readonly float Ratio;

            public ScrollToRatioMessage(float ratio) => Ratio = ratio;
        }
    }

#if ENABLE_VCONTAINER
    // InjectorCache discovers this type by the ViewModel's full name plus "GeneratedInjector".
    [Preserve]
    internal sealed class SingleAxisVirtualScrollViewModelGeneratedInjector : IInjector
    {
        public object CreateInstance(IObjectResolver resolver, IReadOnlyList<IInjectParameter> parameters)
        {
            var publishers = (ReadOnlyMemory<ScrollItemMvvmPublisher>)resolver.ResolveOrParameter(
                typeof(ReadOnlyMemory<ScrollItemMvvmPublisher>), "publishers", parameters);
            var publisher = (IMvvmPublisher)resolver.ResolveOrParameter(typeof(IMvvmPublisher), "publisher", parameters);
            return new SingleAxisVirtualScrollViewModel(publishers, publisher);
        }

        public void Inject(object instance, IObjectResolver resolver, IReadOnlyList<IInjectParameter> parameters)
        {
            // This ViewModel has no injectable fields, properties, or methods.
        }
    }
#endif
}