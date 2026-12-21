using System;
using GameFramework;
using GameFramework.Event;
using GameFramework.Fsm;
using GameFramework.Procedure;

public static class FrameworkLifecycleProbe
{
    private static int shown;
    private static int left;
    private static int received;
    internal static void Main(string[] args)
    {
        Run(args.Length == 1 && args[0] == "observe-upstream-gap");
    }

    public static void Run(bool expectUnpatched = false)
    {
        shown = left = received = 0;
        var events = GameFrameworkSystem.GetModule<IEventManager>();
        var op = GameFrameworkSystem.GetModule<IProcedureManager>();
        var fsm = GameFrameworkSystem.GetModule<IFsmManager>();

        EventHandler<GameEventArgs> onOpened = (_, value) => received += ((LessonOpened)value).Count;
        events.Subscribe(LessonOpened.Key, onOpened);
        op.Initialize(fsm, new Join(), new Classroom());
        op.StartProcedure<Join>();
        Check(op.CurrentProcedure is Join, "framework starts join procedure");
        GameFrameworkSystem.Update(0.02f, 0.02f);
        Check(op.CurrentProcedure is Classroom && shown == 1 && left == 1, "framework transitions to classroom once");
        GameFrameworkSystem.Update(0.02f, 0.02f);
        Check(received == 4, "framework delivers queued classroom event");
        events.Unsubscribe(LessonOpened.Key, onOpened);
        GameFrameworkSystem.Update(0.02f, 0.02f);
        Check(received == 4, "frame updates do not republish");
        var used = ReferencePool.Acquire<LessonOpened>();
        Check(used.Count == 0, "pooled event clears its payload");
        ReferencePool.Release(used);
        GameFrameworkSystem.Shutdown();
        if (expectUnpatched)
        {
            Check(left == 1, "expected the unmodified pinned upstream to skip procedure shutdown");
            Console.WriteLine("REPRO pinned upstream: active procedure receives no shutdown callback");
            return;
        }
        Check(left == 2, "framework shuts down current procedure");
        var reopened = GameFrameworkSystem.GetModule<IEventManager>();
        Check(!ReferenceEquals(events, reopened) && reopened.EventHandlerCount == 0, "clean module restart");
        GameFrameworkSystem.Shutdown();
        Console.WriteLine("PASS patched GameFramework-Next: enter, transition, queue event, release, shutdown, restart");
    }

    private static void Check(bool test, string subject)
    {
        if (!test) throw new InvalidOperationException(subject);
    }

    private sealed class Join : ProcedureBase
    {
        protected internal override void OnUpdate(IFsm<IProcedureManager> owner, float elapsed, float realElapsed) =>
            ChangeState<Classroom>(owner);
        protected internal override void OnLeave(IFsm<IProcedureManager> owner, bool closing) => left++;
    }

    private sealed class Classroom : ProcedureBase
    {
        protected internal override void OnEnter(IFsm<IProcedureManager> owner)
        {
            shown++;
            var e = ReferencePool.Acquire<LessonOpened>();
            e.Count = 4;
            GameFrameworkSystem.GetModule<IEventManager>().Fire(this, e);
        }
        protected internal override void OnLeave(IFsm<IProcedureManager> owner, bool closing) => left++;
    }

    public sealed class LessonOpened : GameEventArgs
    {
        public const int Key = 6250;
        public int Count;
        public override int Id => Key;
        public override void Clear() => Count = 0;
    }
}
