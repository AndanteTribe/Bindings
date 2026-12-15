#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Bindings.Internal;
using UnityEngine;
#if ENABLE_VCONTAINER
using VContainer;
#endif

namespace Bindings
{
    /// <summary>
    /// Assigns compatible ViewModels to registered views and invokes their binding operations.
    /// </summary>
    /// <remarks>
    /// Register <see cref="IView"/> instances in the Inspector, call <see cref="Initialize(IViewModel)"/> for each
    /// ViewModel, and then call <see cref="Run"/>. This component also implements <see cref="IMvvmPublisher"/> to
    /// route rebind requests and messages to its registered views.
    /// </remarks>
#if ENABLE_VCONTAINER
    [InjectIgnore]
#endif
    public sealed class Binder : MonoBehaviour, IMvvmPublisher
    {
        [SerializeField]
        private bool _runOnStart = false;

        [SerializeReference]
        private IView[] _views = Array.Empty<IView>();

        private readonly List<IView> _nextChangedViews = new();
        private CancellationTokenSource? _cancellationTokenSource;

        private void Start()
        {
            if (_runOnStart)
            {
                Run();
            }
        }

        /// <summary>
        /// Assigns each supplied ViewModel to every registered view that accepts it.
        /// </summary>
        /// <param name="viewModels">The ViewModels to assign to compatible views.</param>
        /// <exception cref="InvalidOperationException">
        /// No registered view accepts one of the supplied ViewModels.
        /// </exception>
#if ENABLE_VCONTAINER
        [Inject]
#endif
        public void Initialize(IReadOnlyList<IViewModel> viewModels)
        {
            for (var i = 0; i < viewModels.Count; i++)
            {
                Initialize(viewModels[i]);
            }
        }

        /// <summary>
        /// Assigns a ViewModel to every registered view that accepts it.
        /// </summary>
        /// <param name="viewModel">The ViewModel to assign to compatible views.</param>
        /// <exception cref="InvalidOperationException">No registered view accepts <paramref name="viewModel"/>.</exception>
        public void Initialize(IViewModel viewModel)
        {
            var found = false;
            foreach (var view in _views.AsSpan())
            {
                if (view.CanBind(viewModel))
                {
                    view.Initialize(viewModel);
                    found = true;
                }
            }

            if (!found)
            {
                throw new InvalidOperationException("No view found for view model of type " + viewModel.GetType().FullName + ".");
            }
        }

        /// <summary>
        /// Requests cancellation of pending or active binding operations, then invokes <see cref="IView.BindAsync"/>
        /// on every registered view with a new cancellation token.
        /// </summary>
        /// <remarks>
        /// This method returns after invoking each view; it does not wait for binding operations to complete.
        /// </remarks>
        public void Run()
        {
            if (_cancellationTokenSource is not null)
            {
                _cancellationTokenSource.Cancel();
                _cancellationTokenSource.Dispose();
            }

            _cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(destroyCancellationToken);

            foreach (var view in _views.AsSpan())
            {
                view.BindAsync(_cancellationTokenSource.Token).Forget();
            }
        }

        /// <inheritdoc />
        void IMvvmPublisher.PublishRebindMessage<T>()
        {
            if (_cancellationTokenSource is null)
            {
                return;
            }

            foreach (var view in _nextChangedViews)
            {
                if (view is IView<T>)
                {
                    return;
                }
            }

            foreach (var view in _views.AsSpan())
            {
                if (view is IView<T>)
                {
                    if (_cancellationTokenSource.IsCancellationRequested)
                    {
                        _cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(destroyCancellationToken);
                    }

                    _nextChangedViews.Add(view);
                    RunAsync(view, _nextChangedViews, _cancellationTokenSource.Token).Forget();
                    return;
                }
            }

            throw new InvalidOperationException("No view found for view model of type " + typeof(T).FullName + ".");
        }

        /// <inheritdoc />
        ValueTask IMvvmPublisher.PublishAsync<T>(T message, CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return new ValueTask(Task.FromCanceled(cancellationToken));
            }

            return PublishCoreAsync(this, message, cancellationToken);

            static async ValueTask PublishCoreAsync(Binder self, T message, CancellationToken cancellationToken)
            {
                var views = self._views;
                ValueTask[]? tasks = null;
                var count = 0;
                CancellationTokenSource? source = null;
                Exception? priorError = null;
                try
                {
                    foreach (var view in views)
                    {
                        switch (view)
                        {
                            case IMvvmSubscriber<T> subscriber:
                                subscriber.OnReceivedMessage(message);
                                break;
                            case IAsyncMvvmSubscriber<T> subscriber:
                                if (tasks == null)
                                {
                                    tasks = ArrayPool<ValueTask>.Shared.Rent(views.Length);
                                    cancellationToken = self.destroyCancellationToken is var ct && cancellationToken.CanBeCanceled && cancellationToken != ct
                                        ? (source = CancellationTokenSource.CreateLinkedTokenSource(ct, cancellationToken)).Token : ct;
                                }
                                tasks[count] = subscriber.OnReceivedMessageAsync(message, cancellationToken);
                                count++;
                                break;
                        }
                    }
                }
                catch (Exception ex) when (tasks != null)
                {
                    priorError = ex;
                }

                if (tasks == null)
                {
                    return;
                }
                try
                {
                    // TODO: Avoid using "ValueTaskExtensions" (required to rename)
                    await ValueTaskExtensions.AwaitAllAsync(tasks.AsMemory(0, count), priorError);
                }
                finally
                {
                    ArrayPool<ValueTask>.Shared.Return(tasks, clearArray: true);
                    source?.Dispose();
                }
            }
        }

        [System.Diagnostics.DebuggerNonUserCode]
        private static async ValueTask RunAsync(IView view, IList<IView> nextChangedViews, CancellationToken cancellationToken)
        {
            try
            {
                await BindingScheduler.EnqueueAsync(cancellationToken);
            }
            finally
            {
                _ = nextChangedViews.Remove(view);
            }

            await view.BindAsync(cancellationToken);
        }
    }

#if ENABLE_VCONTAINER
    // InjectorCache discovers this type by the component's full name plus "GeneratedInjector".
    [Preserve]
    internal sealed class BinderGeneratedInjector : IInjector
    {
        public object CreateInstance(IObjectResolver resolver, IReadOnlyList<IInjectParameter> parameters)
        {
            throw new NotSupportedException("Binder must be created as a Unity component.");
        }

        public void Inject(object instance, IObjectResolver resolver, IReadOnlyList<IInjectParameter> parameters)
        {
            var viewModels = (IReadOnlyList<IViewModel>)resolver.ResolveOrParameter(
                typeof(IReadOnlyList<IViewModel>), "viewModels", parameters);
            ((Binder)instance).Initialize(viewModels);
        }
    }
#endif
}