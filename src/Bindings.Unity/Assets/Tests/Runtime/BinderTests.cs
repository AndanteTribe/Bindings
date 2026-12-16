#nullable enable

using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Bindings.Internal;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Bindings.Tests
{
    public sealed class BinderTests
    {
        private Binder _binder = null!;
        private RecordingView _view = null!;

        [SetUp]
        public void SetUp()
        {
            _view = new RecordingView();
            _binder = TestObjects.CreateBinder(_view);
        }

        [TearDown]
        public void TearDown()
        {
            if (_binder != null)
            {
                Object.DestroyImmediate(_binder.gameObject);
            }
        }

        [Test]
        public void InitializeAssignsEveryCompatibleViewAndRejectsMissingModels()
        {
            var second = new RecordingView();
            TestObjects.SetField(_binder, "_views", new IView[] { _view, second });
            var model = new TestViewModel();
            _binder.Initialize(new IViewModel[] { model });
            Assert.That(_view.Model, Is.SameAs(model));
            Assert.That(second.Model, Is.SameAs(model));
            _ = Assert.Throws<InvalidOperationException>(() => _binder.Initialize(new OtherViewModel()));
            _ = Assert.Throws<InvalidOperationException>(() => ((IView)_view).Initialize(new OtherViewModel()));
            Assert.That(((IView)_view).CanBind(new OtherViewModel()), Is.False);
        }

        [UnityTest]
        public IEnumerator RunAsyncCancelsPreviousBindingsAndDestroyCancelsCurrentBindings() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            await _binder.RunAsync();
            var previous = _view.Token;
            Assert.That(previous.IsCancellationRequested, Is.False);
            await _binder.RunAsync();
            Assert.That(previous.IsCancellationRequested, Is.True);
            Assert.That(_view.Token.IsCancellationRequested, Is.False);
            Assert.That(_view.BindCount, Is.EqualTo(2));
            Object.DestroyImmediate(_binder.gameObject);
            Assert.That(_view.Token.IsCancellationRequested, Is.True);
        });

        [Test]
        public void FirstRunOnDestroyedBinderThrowsSynchronously()
        {
            Object.DestroyImmediate(_binder.gameObject);
            _ = Assert.Throws<MissingReferenceException>(() => _binder.RunAsync());
            Assert.That(_view.BindCount, Is.Zero);
        }

        [UnityTest]
        public IEnumerator RunAsyncReturnsCancellationCallbackFailuresBeforeStartingViews() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            await _binder.RunAsync();
            var failure = new ArgumentException("callback");
            using var registration = _view.Token.Register(() => throw failure);

            var pending = _binder.RunAsync(cancellationToken);
            Assert.That(pending.IsFaulted, Is.True);
            var error = Assert.Throws<AggregateException>(() => pending.GetAwaiter().GetResult());
            Assert.That(error.InnerException, Is.SameAs(failure));
            Assert.That(_view.BindCount, Is.EqualTo(1));

            await _binder.RunAsync(cancellationToken);
            Assert.That(_view.BindCount, Is.EqualTo(2));
        });

        [Test]
        public void RunAsyncReturnsSynchronousBindingFailureToTheCaller()
        {
            var failure = new InvalidOperationException("binding");
            TestObjects.SetField(_binder, "_views", new IView[] { new BindingView(_ => throw failure), _view });
            var pending = _binder.RunAsync();
            Assert.That(pending.IsFaulted, Is.True);
            Assert.That(Assert.Throws<InvalidOperationException>(() => pending.GetAwaiter().GetResult()), Is.SameAs(failure));
            Assert.That(_view.BindCount, Is.Zero);
        }

        [UnityTest]
        public IEnumerator RunAsyncStartsAllViewsBeforeWaitingForCompletion() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            using var caller = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var first = new TaskCompletionSource<bool>();
            var last = new TaskCompletionSource<bool>();
            var started = false;
            var firstView = new BindingView(token =>
            {
                started = true;
                return new ValueTask(first.Task);
            });
            var lastStarted = false;
            var lastView = new BindingView(token =>
            {
                lastStarted = true;
                Assert.That(started, Is.True);
                Assert.That(_view.BindCount, Is.EqualTo(1));
                Assert.That(token, Is.EqualTo(_view.Token));
                return new ValueTask(last.Task);
            });
            TestObjects.SetField(_binder, "_views", new IView[] { firstView, _view, lastView });

            var pending = _binder.RunAsync(caller.Token);
            Assert.That(lastStarted, Is.True);
            Assert.That(_view.BindCount, Is.EqualTo(1));
            last.SetResult(true);
            Assert.That(pending.IsCompleted, Is.False);
            first.SetResult(true);
            await pending;
            caller.Cancel();
            Assert.That(_view.Token.IsCancellationRequested, Is.False);
        });

        [UnityTest]
        public IEnumerator PreCancelledRunDoesNotInterruptTheCurrentRun() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            await _binder.RunAsync();
            var token = new CancellationToken(true);
            var pending = _binder.RunAsync(token);
            Assert.That(pending.IsCanceled, Is.True);
            var error = Assert.Catch<OperationCanceledException>(() => pending.GetAwaiter().GetResult());
            Assert.That(error.CancellationToken, Is.EqualTo(token));
            Assert.That(_view.BindCount, Is.EqualTo(1));
            Assert.That(_view.Token.IsCancellationRequested, Is.False);
        });

        [UnityTest]
        public IEnumerator RestartFromCancellationCallbackSupersedesTheInterruptedRun() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            await _binder.RunAsync();
            ValueTask restart = default;
            using var registration = _view.Token.Register(() => restart = _binder.RunAsync());
            await ExpectCancellationAsync(_binder.RunAsync(cancellationToken));
            await restart;
            Assert.That(_view.BindCount, Is.EqualTo(2));
            Assert.That(_view.Token.IsCancellationRequested, Is.False);
            Object.DestroyImmediate(_binder.gameObject);
            Assert.That(_view.Token.IsCancellationRequested, Is.True);
        });

        [UnityTest]
        public IEnumerator CancellingCallerAfterRunAsyncLeavesQueuedRebindIntact() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            using var caller = new CancellationTokenSource();
            await _binder.RunAsync(caller.Token);
            var initialToken = _view.Token;
            var pending = ((IMvvmPublisher)_binder).PublishRebindMessageAsync<TestViewModel>();

            caller.Cancel();
            Canvas.ForceUpdateCanvases();
            await pending;
            Assert.That(initialToken.IsCancellationRequested, Is.False);
            Assert.That(_view.BindCount, Is.EqualTo(2));
            Assert.That(_view.Token.IsCancellationRequested, Is.False);

            var rebindToken = _view.Token;
            await _binder.RunAsync(cancellationToken);
            Assert.That(rebindToken.IsCancellationRequested, Is.True);
        });

        [UnityTest]
        public IEnumerator CancellingInitialBindingDoesNotCancelIndependentRebind() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            using var caller = new CancellationTokenSource();
            var waiting = new BindingView(token => new ValueTask(Task.Delay(Timeout.Infinite, token)));
            TestObjects.SetField(_binder, "_views", new IView[] { _view, waiting });

            var initial = _binder.RunAsync(caller.Token);
            var pending = ((IMvvmPublisher)_binder).PublishRebindMessageAsync<TestViewModel>(cancellationToken);
            caller.Cancel();
            await ExpectCancellationAsync(initial);
            Assert.That(_view.Token.IsCancellationRequested, Is.True);

            Canvas.ForceUpdateCanvases();
            await pending;
            Assert.That(_view.BindCount, Is.EqualTo(2));
            Assert.That(_view.Token.IsCancellationRequested, Is.False);
        });

        [UnityTest]
        public IEnumerator CallerRestartAndDestructionCancelActiveBindings() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            var view = new BindingView(token => new ValueTask(Task.Delay(Timeout.Infinite, token)));
            TestObjects.SetField(_binder, "_views", new IView[] { view });
            using var caller = new CancellationTokenSource();
            var first = _binder.RunAsync(caller.Token);
            caller.Cancel();
            await ExpectCancellationAsync(first);
            var second = _binder.RunAsync();
            var third = _binder.RunAsync(cancellationToken);
            await ExpectCancellationAsync(second);
            Assert.That(third.IsCompleted, Is.False);
            Object.DestroyImmediate(_binder.gameObject);
            await ExpectCancellationAsync(third);
        });

        private static async ValueTask ExpectCancellationAsync(ValueTask pending)
        {
            try
            {
                await pending;
                Assert.Fail("Expected binding to be cancelled.");
            }
            catch (OperationCanceledException) { }
        }

        [UnityTest]
        public IEnumerator CancellationBetweenViewsStopsDispatchAndPreservesStartedFailures() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            using var caller = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var first = new TaskCompletionSource<bool>();
            CancellationToken bindingToken = default;
            var firstView = new BindingView(token =>
            {
                bindingToken = token;
                caller.Cancel();
                return new ValueTask(first.Task);
            });
            TestObjects.SetField(_binder, "_views", new IView[] { firstView, _view });

            var pending = _binder.RunAsync(caller.Token);
            Assert.That(_view.BindCount, Is.Zero);
            Assert.That(pending.IsCompleted, Is.False);
            var failure = new InvalidOperationException("deferred");
            first.SetException(failure);
            try
            {
                await pending;
                Assert.Fail("Expected cancellation and the started binding's failure.");
            }
            catch (AggregateException error)
            {
                Assert.That(error.InnerExceptions.Count, Is.EqualTo(2));
                Assert.That((error.InnerExceptions[0] as OperationCanceledException)?.CancellationToken, Is.EqualTo(bindingToken));
                Assert.That(error.InnerExceptions[1], Is.SameAs(failure));
            }
        });

        [UnityTest]
        public IEnumerator RunAsyncObservesStartedBindingsAfterSynchronousFailure() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            using var caller = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var first = new TaskCompletionSource<bool>();
            var deferred = new InvalidOperationException("deferred");
            var synchronous = new InvalidOperationException("synchronous");
            CancellationToken bindingToken = default;
            TestObjects.SetField(_binder, "_views", new IView[]
            {
                new BindingView(token =>
                {
                    bindingToken = token;
                    return new ValueTask(first.Task);
                }),
                new BindingView(_ => throw synchronous),
                _view
            });

            var pending = _binder.RunAsync(caller.Token);
            Assert.That(pending.IsCompleted, Is.False);
            Assert.That(_view.BindCount, Is.Zero);
            first.SetException(deferred);
            try
            {
                await pending;
                Assert.Fail("Expected both binding failures.");
            }
            catch (AggregateException error)
            {
                CollectionAssert.AreEqual(new[] { synchronous, deferred }, error.InnerExceptions);
            }
            caller.Cancel();
            Assert.That(bindingToken.IsCancellationRequested, Is.False);
        });

        [UnityTest]
        public IEnumerator DeferredBindingFailureReachesAwaitingCaller() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            TestObjects.SetField(_binder, "_views", new IView[] { new BindingView(FailAfterFrameAsync), _view });
            try
            {
                await BindFromCallerAsync(_binder, cancellationToken);
                Assert.Fail("Expected the binding failure.");
            }
            catch (InvalidOperationException error)
            {
                Assert.That(_view.BindCount, Is.EqualTo(1));
                StringAssert.Contains(nameof(FailAfterFrameAsync), error.StackTrace);
                StringAssert.Contains(nameof(BindFromCallerAsync), error.StackTrace);
            }

            static async ValueTask BindFromCallerAsync(Binder binder, CancellationToken token)
                => await binder.RunAsync(token);

            static async ValueTask FailAfterFrameAsync(CancellationToken token)
            {
                await Awaitable.NextFrameAsync(token);
                throw new InvalidOperationException("binding");
            }
        });

        [UnityTest]
        public IEnumerator RunOnStartBindsOnce() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            Object.DestroyImmediate(_binder.gameObject);
            _binder = TestObjects.CreateBinder(_view);
            TestObjects.SetField(_binder, "_runOnStart", true);
            await Awaitable.NextFrameAsync(cancellationToken);
            await Awaitable.NextFrameAsync(cancellationToken);
            Assert.That(_view.BindCount, Is.EqualTo(1));
        });

        [UnityTest]
        public IEnumerator RunOnStartLogsDeferredFailureWithStartInTheStackTrace() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            var pending = new TaskCompletionSource<bool>();
            Object.DestroyImmediate(_binder.gameObject);
            _binder = TestObjects.CreateBinder(new BindingView(_ => new ValueTask(pending.Task)), _view);
            TestObjects.SetField(_binder, "_runOnStart", true);
            await Awaitable.NextFrameAsync(cancellationToken);
            await Awaitable.NextFrameAsync(cancellationToken);
            Assert.That(_view.BindCount, Is.EqualTo(1));

            var failure = new InvalidOperationException("Deferred startup binding failure");
            LogAssert.Expect(LogType.Exception, new Regex(failure.Message));
            pending.SetException(failure);
            await Awaitable.NextFrameAsync(cancellationToken);
            StringAssert.Contains("Bindings.Binder.Start", failure.StackTrace);
        });

        [UnityTest]
        public IEnumerator RebindRequestsAreDeferredAndCoalesced() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            var publisher = (IMvvmPublisher)_binder;
            await publisher.PublishRebindMessageAsync<TestViewModel>();
            Assert.That(_view.BindCount, Is.Zero);
            await _binder.RunAsync();
            var first = publisher.PublishRebindMessageAsync<TestViewModel>();
            var duplicate = publisher.PublishRebindMessageAsync<TestViewModel>();
            Assert.That(first.IsCompleted, Is.False);
            Assert.That(duplicate.IsCompleted, Is.False);
            Assert.That(_view.BindCount, Is.EqualTo(1));
            Canvas.ForceUpdateCanvases();
            Assert.That(_view.BindCount, Is.EqualTo(2));
            await first;
            await duplicate;
            var next = publisher.PublishRebindMessageAsync<TestViewModel>(cancellationToken);
            Canvas.ForceUpdateCanvases();
            await next;
            Assert.That(_view.BindCount, Is.EqualTo(3));
            _ = Assert.Throws<InvalidOperationException>(() => publisher.PublishRebindMessageAsync<OtherViewModel>());
        });

        [UnityTest]
        public IEnumerator RebindsSelectTheFirstMatchingViewBeforeSharing() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            var fallback = new FallbackView();
            TestObjects.SetField(_binder, "_views", new IView[] { _view, fallback });
            await _binder.RunAsync();
            var publisher = (IMvvmPublisher)_binder;

            var other = publisher.PublishRebindMessageAsync<OtherViewModel>();
            var specific = publisher.PublishRebindMessageAsync<TestViewModel>();
            var duplicate = publisher.PublishRebindMessageAsync<IViewModel>(cancellationToken);
            Canvas.ForceUpdateCanvases();
            await other;
            await specific;
            await duplicate;
            Assert.That(_view.BindCount, Is.EqualTo(2));
            Assert.That(fallback.BindCount, Is.EqualTo(2));
        });

        [UnityTest]
        public IEnumerator DuplicateRequestedByAnEarlierViewCompletesInTheSameCanvasUpdate() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            var publisher = (IMvvmPublisher)_binder;
            var fallback = new FallbackView();
            var count = 0;
            ValueTask duplicate = default;
            var first = new BindingView(_ =>
            {
                if (++count == 2)
                {
                    duplicate = publisher.PublishRebindMessageAsync<OtherViewModel>();
                }
                return default;
            });
            TestObjects.SetField(_binder, "_views", new IView[] { first, fallback });
            await _binder.RunAsync();
            var earlier = publisher.PublishRebindMessageAsync<TestViewModel>(cancellationToken);
            var later = publisher.PublishRebindMessageAsync<OtherViewModel>();

            Canvas.ForceUpdateCanvases();
            Assert.That(count, Is.EqualTo(2));
            Assert.That(later.IsCompletedSuccessfully, Is.True);
            Assert.That(duplicate.IsCompletedSuccessfully, Is.True);
            await earlier;
            await later;
            await duplicate;
            Assert.That(fallback.BindCount, Is.EqualTo(2));
        });

        private sealed class FallbackView : IView<IViewModel>
        {
            public int BindCount;

            public void Initialize(IViewModel viewModel) { }

            public ValueTask BindAsync(CancellationToken cancellationToken)
            {
                BindCount++;
                return default;
            }
        }

        [UnityTest]
        public IEnumerator DeferredRebindFailureReachesAllAwaitingCallers() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            var count = 0;
            var view = new BindingView(token => ++count == 2 ? FailAfterFrameAsync(token) : default);
            TestObjects.SetField(_binder, "_views", new IView[] { view });
            await _binder.RunAsync();

            var pending = RequestAsync(_binder, cancellationToken);
            var duplicate = RequestAsync(_binder, default);
            var cancellable = RequestAsync(_binder, cancellationToken);
            Canvas.ForceUpdateCanvases();
            Assert.That(count, Is.EqualTo(2));
            Assert.That(pending.IsCompleted, Is.False);
            Assert.That(duplicate.IsCompleted, Is.False);
            var failure = await pending;
            Assert.That(await duplicate, Is.SameAs(failure));
            Assert.That(await cancellable, Is.SameAs(failure));
            StringAssert.Contains(nameof(FailAfterFrameAsync), failure.StackTrace);
            StringAssert.Contains(nameof(RequestAsync), failure.StackTrace);
            var next = ((IMvvmPublisher)_binder).PublishRebindMessageAsync<TestViewModel>();
            Canvas.ForceUpdateCanvases();
            await next;
            Assert.That(count, Is.EqualTo(3));

            static async ValueTask<InvalidOperationException> RequestAsync(IMvvmPublisher publisher, CancellationToken token)
            {
                try
                {
                    await publisher.PublishRebindMessageAsync<TestViewModel>(token);
                }
                catch (InvalidOperationException error)
                {
                    return error;
                }
                throw new AssertionException("Expected a rebind failure.");
            }

            static async ValueTask FailAfterFrameAsync(CancellationToken token)
            {
                await Awaitable.NextFrameAsync(token);
                throw new InvalidOperationException("rebind");
            }
        });

        [UnityTest]
        public IEnumerator SynchronousRebindFailureIsReturnedByTheFirstMatchingView() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            var failure = new InvalidOperationException("rebind");
            var count = 0;
            var view = new BindingView(_ => ++count == 2 ? throw failure : default);
            TestObjects.SetField(_binder, "_views", new IView[] { view, _view });
            await _binder.RunAsync();

            var publisher = (IMvvmPublisher)_binder;
            var pending = publisher.PublishRebindMessageAsync<TestViewModel>(cancellationToken);
            var duplicate = publisher.PublishRebindMessageAsync<TestViewModel>();
            Canvas.ForceUpdateCanvases();
            Assert.That(pending.IsFaulted, Is.True);
            Assert.That(duplicate.IsFaulted, Is.True);
            var error = Assert.Throws<InvalidOperationException>(() => pending.GetAwaiter().GetResult());
            Assert.That(error, Is.SameAs(failure));
            Assert.That(Assert.Throws<InvalidOperationException>(() => duplicate.GetAwaiter().GetResult()), Is.SameAs(failure));
            Assert.That(count, Is.EqualTo(2));
            Assert.That(_view.BindCount, Is.EqualTo(1));
        });

        [UnityTest]
        public IEnumerator RebindDuringBindingIsDeferredUntilTheNextCanvasUpdate() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            var publisher = (IMvvmPublisher)_binder;
            var count = 0;
            ValueTask next = default;
            var view = new BindingView(_ =>
            {
                if (++count == 2)
                {
                    next = publisher.PublishRebindMessageAsync<TestViewModel>(cancellationToken);
                }
                return default;
            });
            TestObjects.SetField(_binder, "_views", new IView[] { view });
            await _binder.RunAsync();
            var first = publisher.PublishRebindMessageAsync<TestViewModel>();
            var duplicate = publisher.PublishRebindMessageAsync<TestViewModel>();
            Canvas.ForceUpdateCanvases();
            Assert.That(count, Is.EqualTo(2));
            Assert.That(next.IsCompleted, Is.False);
            await first;
            await duplicate;
            Canvas.ForceUpdateCanvases();
            Assert.That(count, Is.EqualTo(3));
            await next;
        });

        [UnityTest]
        public IEnumerator AwaitingARebindCanQueueTheNextRefresh() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            await _binder.RunAsync();
            var pending = RebindTwiceAsync(_binder, cancellationToken);
            Canvas.ForceUpdateCanvases();
            Assert.That(pending.IsCompleted, Is.False);
            Canvas.ForceUpdateCanvases();
            await pending;
            Assert.That(_view.BindCount, Is.EqualTo(3));

            static async ValueTask RebindTwiceAsync(IMvvmPublisher publisher, CancellationToken token)
            {
                await publisher.PublishRebindMessageAsync<TestViewModel>(token);
                await publisher.PublishRebindMessageAsync<TestViewModel>(token);
            }
        });

        [UnityTest]
        public IEnumerator RestartCancelsQueuedRequestsImmediately() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            await _binder.RunAsync();
            var publisher = (IMvvmPublisher)_binder;
            var previous = publisher.PublishRebindMessageAsync<TestViewModel>();
            var fallback = new FallbackView();
            TestObjects.SetField(_binder, "_views", new IView[] { _view, fallback });
            await _binder.RunAsync();
            Assert.That(previous.IsCanceled, Is.True);
            _ = Assert.Catch<OperationCanceledException>(() => previous.GetAwaiter().GetResult());
            Assert.That(_view.BindCount, Is.EqualTo(2));
            var next = publisher.PublishRebindMessageAsync<TestViewModel>();
            var added = publisher.PublishRebindMessageAsync<OtherViewModel>(cancellationToken);
            var duplicate = publisher.PublishRebindMessageAsync<TestViewModel>();
            Canvas.ForceUpdateCanvases();
            await next;
            await added;
            await duplicate;
            Assert.That(_view.BindCount, Is.EqualTo(3));
            Assert.That(fallback.BindCount, Is.EqualTo(2));
        });

        [UnityTest]
        public IEnumerator RebindFromRestartCallbackBelongsToTheNewRun() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            await _binder.RunAsync();
            var publisher = (IMvvmPublisher)_binder;
            var previous = publisher.PublishRebindMessageAsync<TestViewModel>();
            ValueTask replacement = default;
            using var registration = _view.Token.Register(() => replacement = publisher.PublishRebindMessageAsync<TestViewModel>());

            await _binder.RunAsync(cancellationToken);
            await ExpectCancellationAsync(previous);
            Assert.That(replacement.IsCompleted, Is.False);
            var duplicate = publisher.PublishRebindMessageAsync<TestViewModel>();
            Canvas.ForceUpdateCanvases();
            await replacement;
            await duplicate;
            Assert.That(_view.BindCount, Is.EqualTo(3));
        });

        [UnityTest]
        public IEnumerator CanvasUpdateInsideRestartCallbackSkipsThePreviousRun() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            await _binder.RunAsync();
            var publisher = (IMvvmPublisher)_binder;
            var previous = publisher.PublishRebindMessageAsync<TestViewModel>(cancellationToken);
            using var registration = _view.Token.Register(Canvas.ForceUpdateCanvases);

            await _binder.RunAsync();
            await ExpectCancellationAsync(previous);
            Assert.That(_view.BindCount, Is.EqualTo(2));
            Assert.That(_view.Token.IsCancellationRequested, Is.False);
        });

        [UnityTest]
        public IEnumerator DestroyingBinderCancelsSharedAndSubsequentRebinds() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            await _binder.RunAsync();
            var publisher = (IMvvmPublisher)_binder;
            var first = publisher.PublishRebindMessageAsync<TestViewModel>();
            var duplicate = publisher.PublishRebindMessageAsync<TestViewModel>(cancellationToken);

            Object.DestroyImmediate(_binder.gameObject);
            await ExpectCancellationAsync(first);
            await ExpectCancellationAsync(duplicate);
            await ExpectCancellationAsync(publisher.PublishRebindMessageAsync<TestViewModel>());
            Assert.That(_view.BindCount, Is.EqualTo(1));
        });

        [UnityTest]
        public IEnumerator CanvasUpdateInsideDestroyCallbackSkipsTheQueuedRebind() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            await _binder.RunAsync();
            var publisher = (IMvvmPublisher)_binder;
            var pending = publisher.PublishRebindMessageAsync<TestViewModel>(cancellationToken);
            using var registration = _binder.destroyCancellationToken.Register(Canvas.ForceUpdateCanvases);

            Object.DestroyImmediate(_binder.gameObject);
            await ExpectCancellationAsync(pending);
            Assert.That(_view.BindCount, Is.EqualTo(1));
        });

        [UnityTest]
        public IEnumerator CancellingOneRebindAllowsAnotherInTheSameRun() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            var publisher = (IMvvmPublisher)_binder;
            await _binder.RunAsync();
            using var cancellation = new CancellationTokenSource();
            var pending = publisher.PublishRebindMessageAsync<TestViewModel>(cancellation.Token);
            cancellation.Cancel();
            Assert.That(pending.IsCanceled, Is.True);
            await ExpectCancellationAsync(pending);
            Assert.That(publisher.PublishRebindMessageAsync<TestViewModel>(cancellation.Token).IsCanceled, Is.True);
            Assert.That(_view.BindCount, Is.EqualTo(1));
            Assert.That(_view.Token.IsCancellationRequested, Is.False);
            var next = publisher.PublishRebindMessageAsync<TestViewModel>();
            Canvas.ForceUpdateCanvases();
            await next;
            Assert.That(_view.BindCount, Is.EqualTo(2));
        });

        [UnityTest]
        public IEnumerator RebindFromCancellationCallbackSurvivesThePreviousRequestCleanup() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            await _binder.RunAsync();
            var publisher = (IMvvmPublisher)_binder;
            using var caller = new CancellationTokenSource();
            var previous = publisher.PublishRebindMessageAsync<TestViewModel>(caller.Token);
            ValueTask replacement = default;
            using var registration = caller.Token.Register(() => replacement = publisher.PublishRebindMessageAsync<TestViewModel>());

            caller.Cancel();
            await ExpectCancellationAsync(previous);
            Assert.That(replacement.IsCompleted, Is.False);
            var duplicate = publisher.PublishRebindMessageAsync<TestViewModel>(cancellationToken);
            Canvas.ForceUpdateCanvases();
            await replacement;
            await duplicate;
            Assert.That(_view.BindCount, Is.EqualTo(2));
        });

        [UnityTest]
        public IEnumerator CanvasUpdateInsideCancellationCallbackSkipsTheCancelledRebind() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            await _binder.RunAsync();
            var publisher = (IMvvmPublisher)_binder;
            using var caller = new CancellationTokenSource();
            var previous = publisher.PublishRebindMessageAsync<TestViewModel>(caller.Token);
            ValueTask replacement = default;
            using var registration = caller.Token.Register(() =>
            {
                replacement = publisher.PublishRebindMessageAsync<TestViewModel>(cancellationToken);
                Canvas.ForceUpdateCanvases();
            });

            caller.Cancel();
            await ExpectCancellationAsync(previous);
            Assert.That(replacement.IsCompletedSuccessfully, Is.True);
            await replacement;
            Assert.That(_view.BindCount, Is.EqualTo(2));
        });

        [UnityTest]
        public IEnumerator CancellingADuplicateDoesNotCancelTheQueuedRebind() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            var publisher = (IMvvmPublisher)_binder;
            await _binder.RunAsync();
            using var caller = new CancellationTokenSource();
            var first = publisher.PublishRebindMessageAsync<TestViewModel>(cancellationToken);
            var duplicate = publisher.PublishRebindMessageAsync<TestViewModel>(caller.Token);
            Assert.That(duplicate.IsCompleted, Is.False);
            caller.Cancel();
            await ExpectCancellationAsync(duplicate);
            Assert.That(first.IsCompleted, Is.False);
            Canvas.ForceUpdateCanvases();
            await first;
            Assert.That(_view.BindCount, Is.EqualTo(2));
            Assert.That(_view.Token.IsCancellationRequested, Is.False);
        });

        [UnityTest]
        public IEnumerator CancellingTheFirstQueuedRequestCancelsAllWaiters() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            var publisher = (IMvvmPublisher)_binder;
            await _binder.RunAsync();
            using var caller = new CancellationTokenSource();
            var first = publisher.PublishRebindMessageAsync<TestViewModel>(caller.Token);
            var second = publisher.PublishRebindMessageAsync<TestViewModel>(cancellationToken);
            var observer = publisher.PublishRebindMessageAsync<TestViewModel>();
            caller.Cancel();
            Assert.That(first.IsCanceled, Is.True);
            Assert.That(observer.IsCanceled, Is.True);
            await ExpectCancellationAsync(first);
            await ExpectCancellationAsync(second);
            await ExpectCancellationAsync(observer);
            Canvas.ForceUpdateCanvases();
            Assert.That(_view.BindCount, Is.EqualTo(1));
            Assert.That(_view.Token.IsCancellationRequested, Is.False);
        });

        [UnityTest]
        public IEnumerator FirstCallerCancellationDuringBindingIsCooperative() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            using var caller = new CancellationTokenSource();
            var count = 0;
            var view = new BindingView(token =>
            {
                if (++count == 2)
                {
                    caller.Cancel();
                    Assert.That(token.IsCancellationRequested, Is.True);
                }
                return default;
            });
            TestObjects.SetField(_binder, "_views", new IView[] { view });
            await _binder.RunAsync();
            var publisher = (IMvvmPublisher)_binder;
            var first = publisher.PublishRebindMessageAsync<TestViewModel>(caller.Token);
            var second = publisher.PublishRebindMessageAsync<TestViewModel>(cancellationToken);
            Canvas.ForceUpdateCanvases();
            await first;
            await second;
            Assert.That(count, Is.EqualTo(2));
        });

        [UnityTest]
        public IEnumerator CancellingADuplicateDuringBindingPreservesTheSingleUseOperation() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            var completion = BindingValueSource.Create(default, out var version);
            var count = 0;
            CancellationToken bindingToken = default;
            var view = new BindingView(token =>
            {
                bindingToken = token;
                return ++count == 2 ? new ValueTask(completion, version) : default;
            });
            TestObjects.SetField(_binder, "_views", new IView[] { view });
            await _binder.RunAsync();

            var publisher = (IMvvmPublisher)_binder;
            using var firstCaller = new CancellationTokenSource();
            using var secondCaller = new CancellationTokenSource();
            var first = publisher.PublishRebindMessageAsync<TestViewModel>(firstCaller.Token);
            var second = publisher.PublishRebindMessageAsync<TestViewModel>(secondCaller.Token);
            var remaining = publisher.PublishRebindMessageAsync<TestViewModel>(cancellationToken);
            var observer = publisher.PublishRebindMessageAsync<TestViewModel>();
            Canvas.ForceUpdateCanvases();
            Assert.That(count, Is.EqualTo(2));

            Assert.That(second.IsCompleted, Is.False);
            secondCaller.Cancel();
            await ExpectCancellationAsync(second);
            Assert.That(first.IsCompleted, Is.False);
            Assert.That(remaining.IsCompleted, Is.False);
            Assert.That(observer.IsCompleted, Is.False);
            Assert.That(bindingToken.IsCancellationRequested, Is.False);
            completion.Complete();
            await first;
            await remaining;
            await observer;
            firstCaller.Cancel();
            Assert.That(bindingToken.IsCancellationRequested, Is.False);
            Assert.That(count, Is.EqualTo(2));
        });

        [UnityTest]
        public IEnumerator RestartCancelsASharedBindingAndAllItsWaiters() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            var count = 0;
            var view = new BindingView(token => ++count == 2 ? new ValueTask(Task.Delay(Timeout.Infinite, token)) : default);
            TestObjects.SetField(_binder, "_views", new IView[] { view });
            await _binder.RunAsync();
            var publisher = (IMvvmPublisher)_binder;
            var first = publisher.PublishRebindMessageAsync<TestViewModel>();
            var second = publisher.PublishRebindMessageAsync<TestViewModel>(cancellationToken);
            Canvas.ForceUpdateCanvases();
            Assert.That(count, Is.EqualTo(2));
            await _binder.RunAsync();
            await ExpectCancellationAsync(first);
            await ExpectCancellationAsync(second);
            Assert.That(count, Is.EqualTo(3));
        });

        [UnityTest]
        public IEnumerator CancellingADetachedRebindImmediatelyAllowsAReplacement() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            var other = _binder.gameObject.AddComponent<Binder>();
            TestObjects.SetField(other, "_views", new IView[] { new RecordingView() });
            await other.RunAsync();
            var publisher = (IMvvmPublisher)_binder;
            await _binder.RunAsync();
            using var caller = new CancellationTokenSource();
            var first = ((IMvvmPublisher)other).PublishRebindMessageAsync<TestViewModel>();
            var cancelled = publisher.PublishRebindMessageAsync<TestViewModel>(caller.Token);
            ValueTask replacement = default;
            var replace = ReplaceAsync();

            Canvas.ForceUpdateCanvases();
            await replace;
            await ExpectCancellationAsync(cancelled);
            Assert.That(replacement.IsCompleted, Is.False);
            Assert.That(_view.BindCount, Is.EqualTo(1));
            var duplicate = publisher.PublishRebindMessageAsync<TestViewModel>(cancellationToken);
            Canvas.ForceUpdateCanvases();
            await replacement;
            await duplicate;
            Assert.That(_view.BindCount, Is.EqualTo(2));

            async ValueTask ReplaceAsync()
            {
                await first;
                caller.Cancel();
                Assert.That(cancelled.IsCanceled, Is.True);
                replacement = publisher.PublishRebindMessageAsync<TestViewModel>();
            }
        });

        [UnityTest]
        public IEnumerator CallerAndDestructionCancelActiveRebinds() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            var count = 0;
            var view = new BindingView(token => ++count == 1 ? default : new ValueTask(Task.Delay(Timeout.Infinite, token)));
            TestObjects.SetField(_binder, "_views", new IView[] { view });
            await _binder.RunAsync();
            var publisher = (IMvvmPublisher)_binder;
            using var caller = new CancellationTokenSource();
            var first = publisher.PublishRebindMessageAsync<TestViewModel>(caller.Token);
            var duplicate = publisher.PublishRebindMessageAsync<TestViewModel>();
            Canvas.ForceUpdateCanvases();
            Assert.That(count, Is.EqualTo(2));
            caller.Cancel();
            await ExpectCancellationAsync(first);
            await ExpectCancellationAsync(duplicate);
            var next = publisher.PublishRebindMessageAsync<TestViewModel>(cancellationToken);
            Canvas.ForceUpdateCanvases();
            Assert.That(count, Is.EqualTo(3));
            Object.DestroyImmediate(_binder.gameObject);
            await ExpectCancellationAsync(next);
        });

        [UnityTest]
        public IEnumerator ItemPublisherRoutesOnlyToItsCurrentLivingBinder() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            var model = new TestViewModel();
            var publisher = CreateItemPublisher(model);
            var item = (IMvvmPublisher)publisher;
            await item.PublishAsync(1);
            await item.PublishRebindMessageAsync<TestViewModel>();
            publisher.Binder = _binder;
            Assert.That(_view.Model, Is.SameAs(model));
            Assert.That(_view.BindCount, Is.Zero);
            await _binder.RunAsync(cancellationToken);
            Assert.That(_view.BindCount, Is.EqualTo(1));
            await item.PublishAsync(9);
            Assert.That(_view.Message, Is.EqualTo(9));
            var pending = item.PublishRebindMessageAsync<TestViewModel>(cancellationToken);
            Canvas.ForceUpdateCanvases();
            await pending;
            Assert.That(_view.BindCount, Is.EqualTo(2));
            publisher.Binder = null;
            await item.PublishAsync(10);
            Assert.That(_view.Message, Is.EqualTo(9));
            publisher.Binder = _binder;
            Object.DestroyImmediate(_binder.gameObject);
            await item.PublishAsync(11);
            Assert.That(_view.Message, Is.EqualTo(9));
            Assert.That(publisher.Binder, Is.Null);
        });

        private static ScrollItemMvvmPublisher CreateItemPublisher(TestViewModel model)
        {
            var publisher = ScrollItemMvvmPublisher.Create(out var container);
            container.Register(model);
            return publisher;
        }

#if DEBUG || UNITY_ENABLE_CHECKS
        [Test]
        public void DebugMessageOnlyInitializesMatchingViews()
        {
            new DebugBindMessage(new OtherViewModel()).BindTo(_view);
            Assert.That(_view.Model, Is.Null);
            var model = new TestViewModel();
            new DebugBindMessage(model).BindTo(_view);
            Assert.That(_view.Model, Is.SameAs(model));
        }
#endif

        [Test]
        public void SchedulerReturnsCancelledTaskForAlreadyCancelledToken()
        {
            var token = new CancellationToken(true);
            var pending = BindingScheduler.EnqueueAsync(token).GetAwaiter();
            Assert.That(pending.IsCompleted, Is.True);
            var exception = Assert.Catch<OperationCanceledException>(() => pending.GetResult());
            Assert.That(exception.CancellationToken, Is.EqualTo(token));
        }

        [UnityTest]
        public IEnumerator CancellingOneQueuedBindingDoesNotCancelOtherRequests() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            using var cancellation = new CancellationTokenSource();
            var cancelled = BindingScheduler.EnqueueAsync(cancellation.Token).GetAwaiter();
            var remaining = BindingScheduler.EnqueueAsync(cancellationToken);

            cancellation.Cancel();
            Assert.That(cancelled.IsCompleted, Is.True);
            _ = Assert.Catch<OperationCanceledException>(() => cancelled.GetResult());
            Assert.That(remaining.GetAwaiter().IsCompleted, Is.False);
            Canvas.ForceUpdateCanvases();
            await remaining;
        });

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void ConsumingAQueuedCancellationPreservesTheOrderOfRemainingBindings(int cancelledIndex)
        {
            using var cancellation = new CancellationTokenSource();
            var order = new List<int>();
            var pending = new[] { RecordAsync(0), RecordAsync(1), RecordAsync(2) };

            cancellation.Cancel();
            Assert.That(pending[cancelledIndex].IsCanceled, Is.True);
            _ = Assert.Catch<OperationCanceledException>(() => pending[cancelledIndex].GetAwaiter().GetResult());
            pending[cancelledIndex] = RecordAsync(3);

            Canvas.ForceUpdateCanvases();
            foreach (var task in pending)
            {
                Assert.That(task.IsCompletedSuccessfully, Is.True);
                task.GetAwaiter().GetResult();
            }
            var expected = new List<int> { 0, 1, 2, 3 };
            expected.RemoveAt(cancelledIndex);
            Assert.That(order, Is.EqualTo(expected));

            async ValueTask RecordAsync(int index)
            {
                var token = index == cancelledIndex ? cancellation.Token : default;
                await BindingScheduler.EnqueueAsync(token);
                order.Add(index);
            }
        }

        [Test]
        public void InlineCancellationPreservesTheTokenAfterSourceDisposal()
        {
            var cancellation = new CancellationTokenSource();
            var token = cancellation.Token;
            var first = BindingScheduler.EnqueueAsync(default).GetAwaiter();
            var before = BindingScheduler.EnqueueAsync(default).GetAwaiter();
            var later = BindingScheduler.EnqueueAsync(token).GetAwaiter();
            var after = BindingScheduler.EnqueueAsync(default).GetAwaiter();
            var completedInline = false;
            ConfiguredValueTaskAwaitable.ConfiguredValueTaskAwaiter next = default;
            first.OnCompleted(() =>
            {
                first.GetResult();
                next = BindingScheduler.EnqueueAsync(default).GetAwaiter();
                using (cancellation)
                {
                    cancellation.Cancel();
                    completedInline = later.IsCompleted && !before.IsCompleted && !after.IsCompleted;
                }
            });

            Canvas.ForceUpdateCanvases();
            Assert.That(completedInline, Is.True);
            Assert.That(before.IsCompleted, Is.True);
            Assert.That(after.IsCompleted, Is.True);
            before.GetResult();
            after.GetResult();
            var error = Assert.Catch<OperationCanceledException>(() => later.GetResult());
            Assert.That(error.CancellationToken, Is.EqualTo(token));
            Assert.That(next.IsCompleted, Is.False);
            Canvas.ForceUpdateCanvases();
            Assert.That(next.IsCompleted, Is.True);
            next.GetResult();
        }

        [Test]
        public void NestedCanvasUpdateCannotRunNewBindingsAheadOfTheCurrentBatch()
        {
            var first = BindingScheduler.EnqueueAsync(default).GetAwaiter();
            var second = BindingScheduler.EnqueueAsync(default).GetAwaiter();
            ConfiguredValueTaskAwaitable.ConfiguredValueTaskAwaiter next = default;
            var secondWasPending = false;
            first.OnCompleted(() =>
            {
                first.GetResult();
                next = BindingScheduler.EnqueueAsync(default).GetAwaiter();
                Canvas.ForceUpdateCanvases();
                secondWasPending = !second.IsCompleted;
            });

            Canvas.ForceUpdateCanvases();
            Assert.That(secondWasPending, Is.True);
            Assert.That(second.IsCompleted, Is.True);
            second.GetResult();
            Assert.That(next.IsCompleted, Is.False);

            Canvas.ForceUpdateCanvases();
            Assert.That(next.IsCompleted, Is.True);
            next.GetResult();
        }
    }
}