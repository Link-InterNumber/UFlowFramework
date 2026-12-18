using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace PowerCellStudio.Tests
{
    public class ModuleRegistryTests
    {
        private readonly List<string> _events = new List<string>();

        [SetUp]
        public void SetUp() => _events.Clear();

        private class Dependency : IModule
        {
            private readonly List<string> _events;
            public Dependency(List<string> events) { _events = events; }
            public void OnInit() => _events.Add("dependency:init");
            public void Dispose() => _events.Add("dependency:dispose");
        }

        private class Consumer : IModule, IEventModule, IExecutionModule, IFixedExecutionModule, ILaterExecutionModule
        {
            private readonly List<string> _events;
            public Consumer(List<string> events) { _events = events; }
            public bool inExecution { get; set; }
            public void OnInit() => _events.Add("consumer:init");
            public void RegisterEvent() => _events.Add("consumer:register");
            public void UnRegisterEvent() => _events.Add("consumer:unregister");
            public void Execute(float dt) => _events.Add($"update:{dt}");
            public void FixedExecute(float dt) => _events.Add($"fixed:{dt}");
            public void LaterExecute(float dt) => _events.Add($"late:{dt}");
            public void Dispose() => _events.Add("consumer:dispose");
        }

        private class Broken : IModule
        {
            private readonly List<string> _events;
            public Broken(List<string> events) { _events = events; }
            public void OnInit() { _events.Add("broken:init"); throw new InvalidOperationException("init failed"); }
            public void Dispose() => _events.Add("broken:dispose");
        }

        private class BrokenEvents : IEventModule
        {
            private readonly List<string> _events;
            public BrokenEvents(List<string> events) { _events = events; }
            public void OnInit() => _events.Add("events:init");
            public void RegisterEvent() { _events.Add("events:register"); throw new InvalidOperationException(); }
            public void UnRegisterEvent() => _events.Add("events:unregister");
            public void Dispose() => _events.Add("events:dispose");
        }

        [Test]
        public void InitializesInDependencyOrderAndDisposesInReverse()
        {
            var registry = new ModuleRegistry();
            registry.Register(() => new Consumer(_events), dependencies: new[] { typeof(Dependency) });
            registry.Register(() => new Dependency(_events));
            registry.Initialize();
            Assert.That(registry.Get<Dependency>(), Is.Not.Null);
            Assert.That(registry.Get<Consumer>(), Is.Not.Null);
            registry.Dispose();
            registry.Dispose();
            Assert.That(_events, Is.EqualTo(new[]
            {
                "dependency:init", "consumer:init", "consumer:register",
                "consumer:unregister", "consumer:dispose", "dependency:dispose"
            }));
        }

        [Test]
        public void FailedInitializationRollsBackIncludingFailedInstance()
        {
            var registry = new ModuleRegistry();
            registry.Register(() => new Dependency(_events));
            registry.Register(() => new Broken(_events), dependencies: new[] { typeof(Dependency) });
            Assert.Throws<InvalidOperationException>(() => registry.Initialize());
            Assert.That(_events, Is.EqualTo(new[] { "dependency:init", "broken:init", "broken:dispose", "dependency:dispose" }));
            Assert.That(registry.Get<Dependency>(), Is.Null);
            registry.Dispose();
        }

        [Test]
        public void FailedFactoryAndEventRegistrationRollBack()
        {
            var factoryFailure = new ModuleRegistry();
            factoryFailure.Register(() => new Dependency(_events));
            factoryFailure.Register<Broken>(() => throw new InvalidOperationException("factory failed"));
            Assert.Throws<InvalidOperationException>(() => factoryFailure.Initialize());
            Assert.That(_events, Is.EqualTo(new[] { "dependency:init", "dependency:dispose" }));

            _events.Clear();
            var eventFailure = new ModuleRegistry();
            eventFailure.Register(() => new BrokenEvents(_events));
            Assert.Throws<InvalidOperationException>(() => eventFailure.Initialize());
            Assert.That(_events, Is.EqualTo(new[] { "events:init", "events:register", "events:unregister", "events:dispose" }));
        }

        [Test]
        public void MissingAndCyclicDependenciesFailBeforeFactoriesRun()
        {
            var missing = new ModuleRegistry();
            missing.Register(() => new Consumer(_events), dependencies: new[] { typeof(Dependency) });
            Assert.Throws<InvalidOperationException>(() => missing.Initialize());
            var cycle = new ModuleRegistry();
            cycle.Register(() => new Consumer(_events), dependencies: new[] { typeof(Dependency) });
            cycle.Register(() => new Dependency(_events), dependencies: new[] { typeof(Consumer) });
            Assert.Throws<InvalidOperationException>(() => cycle.Initialize());
            Assert.That(_events, Is.Empty);
        }

        [Test]
        public void DispatchesTicksAndHonorsExecutionFlag()
        {
            var registry = new ModuleRegistry();
            registry.Register(() => new Consumer(_events));
            registry.Initialize();
            _events.Clear();
            registry.Tick(1);
            registry.FixedTick(2);
            registry.LateTick(3);
            registry.Get<Consumer>().inExecution = false;
            registry.Tick(4);
            registry.FixedTick(5);
            registry.LateTick(6);
            Assert.That(_events, Is.EqualTo(new[] { "update:1", "fixed:2", "late:3" }));
            registry.Dispose();
        }

        [Test]
        public void DisposalContinuesAfterErrors()
        {
            var registry = new ModuleRegistry();
            registry.Register(() => new Dependency(_events));
            registry.Register(() => new Consumer(_events), _ => throw new InvalidOperationException("release failed"));
            registry.Initialize();
            Assert.Throws<AggregateException>(() => registry.Dispose());
            Assert.That(_events, Does.Contain("dependency:dispose"));
            Assert.DoesNotThrow(() => registry.Dispose());
        }
    }
}
