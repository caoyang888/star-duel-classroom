using Nova.Television;
using UnityEngine;
using UnityEngine.Scripting;

namespace Nova.TvPilot
{
    public sealed class AndroidRemoteBridge : MonoBehaviour
    {
        private static long sequence;
        private long epoch;
        private bool active;
        private bool tried;
        private TvRemoteCapture desired;
        private ClassroomPilotView owner;

        internal void Initialize(ClassroomPilotView view) => owner = view;

        internal bool Capture(TvRemoteCapture capture)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (tried && desired == capture) return active;
            tried = true;
            desired = capture;
            epoch = ++sequence;
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                    activity.Call("novaConfigureRemoteMode", gameObject.name, epoch, (int)capture);
                active = capture != TvRemoteCapture.None;
                owner.ResetPilotRemote();
            }
            catch (AndroidJavaException)
            {
                // A non-TV Activity stays on the ordinary Unity keyboard/focus path.
                active = false;
            }
            return active;
#else
            return false;
#endif
        }

        [Preserve] public void OnNovaAndroidRemote(string message)
        {
            if (!active || owner == null ||
                !NativeRemoteFrame.TryRead(message, epoch, out var code, out var down, out var reset)) return;
            if (reset) owner.ResetPilotRemote();
            else owner.OnPilotAndroidKey(code, down);
        }

        private void OnDisable() => Capture(TvRemoteCapture.None);
    }
}
