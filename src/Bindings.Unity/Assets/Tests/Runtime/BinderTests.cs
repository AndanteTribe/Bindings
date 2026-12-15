#nullable enable

using System;
using System.Collections;
using System.Collections.Generic;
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
            publisher.PublishRebindMessage<TestViewModel>();
            Assert.That(_view.BindCount, Is.Zero);
            await _binder.RunAsync();
            publisher.PublishRebindMessage<TestViewModel>();
            publisher.PublishRebindMessage<TestViewModel>();
            Assert.That(_view.BindCount, Is.EqualTo(1));
            Canvas.ForceUpdateCanvases();
            await Awaitable.NextFrameAsync(cancellationToken);
            Assert.That(_view.BindCount, Is.EqualTo(2));
            publisher.PublishRebindMessage<TestViewModel>();
            Canvas.ForceUpdateCanvases();
            await Awaitable.NextFrameAsync(cancellationToken);
            Assert.That(_view.BindCount, Is.EqualTo(3));
            _ = Assert.Throws<InvalidOperationException>(() => publisher.PublishRebindMessage<OtherViewModel>());
        });

        [UnityTest]
        public IEnumerator RestartRemovesCancelledRequestsFromTheScheduler() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            await _binder.RunAsync();
            ((IMvvmPublisher)_binder).PublishRebindMessage<TestViewModel>();
            await _binder.RunAsync();
            Canvas.ForceUpdateCanvases();
            await Awaitable.NextFrameAsync(cancellationToken);
            Assert.That(_view.BindCount, Is.EqualTo(2));
            ((IMvvmPublisher)_binder).PublishRebindMessage<TestViewModel>();
            Canvas.ForceUpdateCanvases();
            await Awaitable.NextFrameAsync(cancellationToken);
            Assert.That(_view.BindCount, Is.EqualTo(3));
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

        [Test]
        public void DebugMessageOnlyInitializesMatchingViews()
        {
            new DebugBindMessage(new OtherViewModel()).BindTo(_view);
            Assert.That(_view.Model, Is.Null);
            var model = new TestViewModel();
            new DebugBindMessage(model).BindTo(_view);
            Assert.That(_view.Model, Is.SameAs(model));
        }

        [Test]
        public void SchedulerReturnsCancelledTaskForAlreadyCancelledToken()
        {
            var token = new CancellationToken(true);
            var pending = BindingScheduler.EnqueueAsync(token);
            Assert.That(pending.IsCanceled, Is.True);
            var exception = Assert.Catch<OperationCanceledException>(() => pending.GetAwaiter().GetResult());
            Assert.That(exception.CancellationToken, Is.EqualTo(token));
        }

        [UnityTest]
        public IEnumerator CancellingOneQueuedBindingDoesNotCancelOtherRequests() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            using var cancellation = new CancellationTokenSource();
            var cancelled = BindingScheduler.EnqueueAsync(cancellation.Token).AsTask();
            var remaining = BindingScheduler.EnqueueAsync(cancellationToken).AsTask();

            cancellation.Cancel();
            Assert.That(cancelled.IsCanceled, Is.True);
            Assert.That(remaining.IsCompleted, Is.False);
            Canvas.ForceUpdateCanvases();
            await remaining;
            Assert.That(cancelled.IsCanceled, Is.True);
        });

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void CancellingAQueuedBindingPreservesOrderWhenItsSourceIsReused(int cancelledIndex)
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
                await BindingScheduler.EnqueueAsync(token).ConfigureAwait(false);
                order.Add(index);
            }
        }

        [Test]
        public void InlineCancellationPreservesTheTokenAfterSourceDisposal()
        {
            var cancellation = new CancellationTokenSource();
            var token = cancellation.Token;
            var first = BindingScheduler.EnqueueAsync(default).ConfigureAwait(false).GetAwaiter();
            var later = BindingScheduler.EnqueueAsync(token);
            ValueTask next = default;
            first.OnCompleted(() =>
            {
                first.GetResult();
                next = BindingScheduler.EnqueueAsync(default);
                using (cancellation)
                {
                    cancellation.Cancel();
                }
            });

            Canvas.ForceUpdateCanvases();
            Assert.That(later.IsCanceled, Is.True);
            var error = Assert.Catch<OperationCanceledException>(() => later.GetAwaiter().GetResult());
            Assert.That(error.CancellationToken, Is.EqualTo(token));
            Assert.That(next.IsCompleted, Is.False);
            Canvas.ForceUpdateCanvases();
            Assert.That(next.IsCompletedSuccessfully, Is.True);
            next.GetAwaiter().GetResult();
        }

        [Test]
        public void NestedCanvasUpdateCannotRunNewBindingsAheadOfTheCurrentBatch()
        {
            var first = BindingScheduler.EnqueueAsync(default).ConfigureAwait(false).GetAwaiter();
            var second = BindingScheduler.EnqueueAsync(default);
            ValueTask next = default;
            var secondWasPending = false;
            first.OnCompleted(() =>
            {
                first.GetResult();
                next = BindingScheduler.EnqueueAsync(default);
                Canvas.ForceUpdateCanvases();
                secondWasPending = !second.IsCompleted;
            });

            Canvas.ForceUpdateCanvases();
            Assert.That(secondWasPending, Is.True);
            Assert.That(second.IsCompletedSuccessfully, Is.True);
            second.GetAwaiter().GetResult();
            Assert.That(next.IsCompleted, Is.False);

            Canvas.ForceUpdateCanvases();
            Assert.That(next.IsCompletedSuccessfully, Is.True);
            next.GetAwaiter().GetResult();
        }
    }
}