#nullable enable

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;

namespace Bindings.Tests
{
    internal static class TestObjects
    {
        public static void SetField(object target, string name, object value)
        {
            var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, name);
            field!.SetValue(target, value);
        }

        public static Binder CreateBinder(params IView[] views)
        {
            var binder = new GameObject("Test Binder", typeof(RectTransform)).AddComponent<Binder>();
            SetField(binder, "_views", views);
            return binder;
        }
    }

    internal sealed class TestViewModel : IViewModel
    {
    }

    internal sealed class OtherViewModel : IViewModel
    {
    }

    internal sealed class BindingView : IView<TestViewModel>
    {
        private readonly Func<CancellationToken, ValueTask> _bind;

        public BindingView(Func<CancellationToken, ValueTask> bind) => _bind = bind;
        public void Initialize(TestViewModel viewModel) { }
        public ValueTask BindAsync(CancellationToken cancellationToken) => _bind(cancellationToken);
    }

    [Serializable]
    internal sealed class RecordingView : IView<TestViewModel>, IMvvmSubscriber<int>
    {
        [NonSerialized]
        public TestViewModel? Model;
        public int BindCount;
        public int Message;
        [NonSerialized]
        public CancellationToken Token;

        public void Initialize(TestViewModel viewModel) => Model = viewModel;

        public ValueTask BindAsync(CancellationToken cancellationToken)
        {
            BindCount++;
            Token = cancellationToken;
            return default;
        }

        public void OnReceivedMessage(int message) => Message = message;
    }

    internal sealed class RecordingPublisher : IMvvmPublisher
    {
        public readonly List<object> Messages = new();
        public ValueTask PublishResult;
        public int RebindCount;

        public ValueTask PublishRebindMessageAsync<T>(CancellationToken cancellationToken = default) where T : IViewModel
        {
            RebindCount++;
            return default;
        }

        public ValueTask PublishAsync<T>(T message, CancellationToken cancellationToken = default)
        {
            Messages.Add(message!);
            return PublishResult;
        }
    }
}