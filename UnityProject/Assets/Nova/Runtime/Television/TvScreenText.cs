using System.Linq;

namespace Nova.Television
{
    public static class TvScreenText
    {
        public static string Status(ClassroomView view)
        {
            if (view == null) return "输入老师电脑的地址和房间码";
            if (view.Problem == ConnectionProblem.RoomFull) return "课堂座位已满，请让老师清理空座或另开课堂";
            if (view.Problem == ConnectionProblem.RoomStarted) return "课堂已经开始，不能中途加入，请联系老师";
            if (view.Problem == ConnectionProblem.JoinRejected) return "进房失败，请核对房间码或确认课堂尚未开始";
            if (view.Problem == ConnectionProblem.SeatExpired) return "原座位已失效。请确认主持电脑和房间码；主机若已重开，请输入新房间码。";
            if (view.Problem == ConnectionProblem.Incompatible || view.State == LinkState.Incompatible)
                return "电视端与主机版本不兼容";
            if (view.State == LinkState.Reconnecting ||
                (view.State == LinkState.WaitingForSnapshot && view.Problem == ConnectionProblem.HostUnavailable))
                return "连接中断，正在恢复原座位…";
            if (view.Problem == ConnectionProblem.HostUnavailable) return "无法连接老师的电脑，请检查局域网";
            if (view.State != LinkState.Live || view.Frame == null) return "正在连接…";
            var frame = view.Frame;
            switch (frame.Snapshot.Phase)
            {
                case RoomPhase.QuestionOpen:
                    if (frame.Snapshot.Submitted) return "已交卷，等待揭晓";
                    if (view.AwaitingReceipt) return "交卷中…";
                    if (!view.CanAnswer) return "等待主机同步";
                    return frame.Snapshot.Multiple ? "多选：按数字切换选项，确认交卷" : "单选：按 1–4 或移动后按确认";
                case RoomPhase.Reveal: return "本题得分 " + frame.Score.GetValueOrDefault();
                case RoomPhase.Results: return "课堂结束 · 累计 " + frame.TotalScore + " 分";
                default: return frame.Ready ? "已就绪，等待老师开始" : "已加入，请确认就绪";
            }
        }

        public static string ChoiceReview(PlayerFrame frame, int index)
        {
            if (frame == null || !frame.HasReview || index < 0 || index >= frame.Snapshot.ChoiceIds.Count)
                return "";
            var id = frame.Snapshot.ChoiceIds[index];
            bool correct = frame.CorrectChoiceIds.Contains(id);
            bool selected = frame.SubmittedChoiceIds.Contains(id);
            if (correct) return selected ? "（正确 · 已选）" : "（正确）";
            return selected ? "（选错）" : "";
        }

        public static string Stage(PlayerFrame frame)
        {
            if (frame == null || !frame.HasStage || frame.Snapshot.Phase == RoomPhase.Lobby ||
                frame.Snapshot.Phase == RoomPhase.Results) return "";

            string charge = $"蓄力 {frame.Charge}/3";
            switch (frame.Cue)
            {
                case StageCue.Ultimate: return "大招爆发";
                case StageCue.Hit: return frame.Streak > 1 ? $"{frame.Streak} 连对 · {charge}" : "答对了 · " + charge;
                case StageCue.Miss: return "再接再厉 · " + charge;
                case StageCue.Unanswered: return "本题未作答 · " + charge;
                default: return charge;
            }
        }

        public static int SecondsLeft(PlayerFrame frame, long elapsedMs)
        {
            if (frame?.Snapshot.Phase != RoomPhase.QuestionOpen) return 0;
            var remaining = System.Math.Max(0, frame.RemainingMs - System.Math.Max(0, elapsedMs));
            return (int)System.Math.Min(180, System.Math.Ceiling(remaining / 1000.0));
        }
    }
}
