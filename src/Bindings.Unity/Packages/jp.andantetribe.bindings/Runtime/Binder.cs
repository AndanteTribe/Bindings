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
    /// ViewModel, and then call <see cref="RunAsync"/>. This component also implements <see cref="IMvvmPublisher"/> to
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

        private async void Start()
        {
            if (!_runOnStart)
            {
                return;
            }

            try
            {
                await RunAsync();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (Debug.isDebugBuild)
                {
                    Debug.LogException(ex);
                }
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
        /// Requests cancellation of the previous run, then starts bindings in registration order before awaiting them.
        /// </summary>
        /// <param name="cancellationToken">
        /// Applies only to this call. An already cancelled token leaves the current run intact.
        /// </param>
        /// <returns>Completes after all started bindings finish. Await to observe failures or cancellation.</returns>
        /// <exception cref="MissingReferenceException">
        /// The binder was destroyed before its destruction token was first accessed.
        /// </exception>
        public ValueTask RunAsync(CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return new ValueTask(Task.FromCanceled(cancellationToken));
            }

            var lifetimeToken = destroyCancellationToken;
            var views = _views;
            var tasks = ArrayPool<ValueTask>.Shared.Rent(views.Length);
            var count = 0;
            CancellationTokenSource? source = null;
            Exception? priorError = null;
            try
            {
                var previous = _cancellationTokenSource;
                _cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken);

                // A cancellation callback can re-enter RunAsync and dispose this run's source.
                var currentToken = _cancellationTokenSource.Token;
                using (previous)
                {
                    previous?.Cancel();
                }

                cancellationToken = cancellationToken.CanBeCanceled && cancellationToken != lifetimeToken
                    ? (source = CancellationTokenSource.CreateLinkedTokenSource(currentToken, cancellationToken)).Token
                    : currentToken;

                for (; count < views.Length; count++)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        priorError = new OperationCanceledException(cancellationToken);
                        break;
                    }
                    tasks[count] = views[count].BindAsync(cancellationToken);
                }
            }
            catch (Exception ex)
            {
                priorError = ex;
            }

            var pending = tasks.AsMemory(0, count).AwaitAllAsync(priorError);
            if (pending.IsCompleted)
            {
                Release(tasks, count, source);
                return pending;
            }
            return RunCoreAsync(pending, tasks, count, source);

            static async ValueTask RunCoreAsync(ValueTask pending, ValueTask[] tasks, int count, CancellationTokenSource? source)
            {
                try
                {
                    await pending;
                }
                finally
                {
                    Release(tasks, count, source);
                }
            }

            static void Release(ValueTask[] tasks, int count, CancellationTokenSource? source)
            {
                Array.Clear(tasks, 0, count);
                ArrayPool<ValueTask>.Shared.Return(tasks);
                source?.Dispose();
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
                    await tasks.AsMemory(0, count).AwaitAllAsync(priorError);
                }
                finally
                {
                    Array.Clear(tasks, 0, count);
                    ArrayPool<ValueTask>.Shared.Return(tasks);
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