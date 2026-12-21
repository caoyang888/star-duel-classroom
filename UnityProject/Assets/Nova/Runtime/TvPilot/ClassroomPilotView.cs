using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Nova.Television;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Nova.TvPilot
{
    // Deliberately a replaceable pilot view, not a second game framework.
    public sealed class ClassroomPilotView : MonoBehaviour
    {
        [SerializeField] private Font classroomFont;
        [SerializeField] private string preferredThemeId;
        private Color Ink => ThemeColor(theme.Ink);
        private Color Panel => ThemeColor(theme.Panel);
        private Color Focus => ThemeColor(theme.Focus);
        private Color Selected => ThemeColor(theme.Selected);

        private static Color32 ThemeColor(uint rgb) => new Color32((byte)(rgb >> 16),
            (byte)(rgb >> 8), (byte)rgb, 255);

        private static readonly (KeyCode key, int android)[] PilotKeys =
        {
            (KeyCode.UpArrow,19),(KeyCode.DownArrow,20),(KeyCode.LeftArrow,21),(KeyCode.RightArrow,22),
            (KeyCode.Return,66),(KeyCode.KeypadEnter,160),(KeyCode.Escape,4),
            (KeyCode.Alpha1,8),(KeyCode.Alpha2,9),(KeyCode.Alpha3,10),(KeyCode.Alpha4,11),
            (KeyCode.Keypad1,145),(KeyCode.Keypad2,146),(KeyCode.Keypad3,147),(KeyCode.Keypad4,148)
        };

        private AndroidRemoteBridge androidRemote;
        private Font font;
        private TvThemeSettings theme = TvThemeSettings.Default;
        private bool ownsFont;
        private RectTransform joinPanel, gamePanel;
        private InputField hostField, portField, codeField;
        private Text connectionStatus, heading, prompt, progress, countdown, stageStatus;
        private readonly DuelCueGate duelCues = new DuelCueGate();
        private readonly Image[] chargeSegments = new Image[3];
        private RectTransform chargeGauge;
        private double pulseEnd;
        private StageCue activePulse;
        private TvSnapshot pulseSnapshot;
        private long pulseGeneration;
        private readonly Text[] choices = new Text[4];
        private Button ready, enter, submitChoice, leave, search;
        private readonly Button[] foundButtons = new Button[3];
        private System.Collections.Generic.IReadOnlyList<LanRoom> foundRooms = Array.Empty<LanRoom>();
        private double searchExpires;
        private CancellationTokenSource discovery;
        private Button leaveConfirm, stay;
        private RectTransform exitPanel;
        private RectTransform exitOverlay;
        private RawImage illustration;
        private AspectRatioFitter imageFit;
        private Texture2D illustrationTexture;
        private CancellationTokenSource lifetime, imageLoad;
        private ClassroomConnection connection;
        private PlayerFrame lastFrame;
        private double frameTime;
        private string requestedImage;
        private string error;
        private long previousGeneration = -1;
        private bool readyBusy;

        private void Awake()
        {
            font = classroomFont;
            if (font == null)
            {
                font = Font.CreateDynamicFontFromOSFont(
                    new[] { "Noto Sans CJK SC", "Noto Sans SC", "PingFang SC", "Microsoft YaHei" }, 48);
                ownsFont = font != null;
            }
            if (font == null) font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (FindObjectOfType<EventSystem>() == null)
                new GameObject("Pilot EventSystem", typeof(EventSystem), typeof(StandaloneInputModule)).transform.SetParent(transform);
            var palettes = Resources.Load<TextAsset>("Nova/classroom_tbtvtheme");
            var modes = Resources.Load<TextAsset>("Nova/classroom_tbtvmode");
            if (!TvThemeSettings.TryLoad(palettes?.bytes, modes?.bytes, TvThemeSettings.ClassroomModeId,
                preferredThemeId, out theme))
            {
                theme = TvThemeSettings.Default;
                Debug.LogWarning("NOVA TV pilot theme table missing or invalid; using safe defaults.");
            }
            Build();
            androidRemote = gameObject.AddComponent<AndroidRemoteBridge>();
            androidRemote.Initialize(this);
        }

        private void Start() => EventSystem.current.SetSelectedGameObject(hostField.gameObject);

        private void Update()
        {
            var view = connection?.View;
            var options = view?.Frame?.Snapshot;
            var route = TvRemoteRouting.CaptureFor(options?.Phase, exitOverlay.gameObject.activeSelf);
            bool nativeCapture = androidRemote.Capture(route);
            if (!nativeCapture && connection != null)
            {
                if (route == TvRemoteCapture.Classroom)
                    PollKeys();
                else if (route == TvRemoteCapture.BackOnly && Input.GetKeyDown(KeyCode.Escape))
                    HandleBack();
            }
            view = connection?.View;
            var frame = view?.Frame;
            bool joined = frame != null;
            joinPanel.gameObject.SetActive(!joined);
            gamePanel.gameObject.SetActive(joined);
            enter.interactable = connection == null;
            search.interactable = connection == null && discovery == null;
            if (foundRooms.Count > 0 && Time.realtimeSinceStartupAsDouble > searchExpires) HideRoomResults();
            connectionStatus.text = error ?? TvScreenText.Status(view);
            UpdateDuelFeedback(frame, view?.Generation ?? -1, view?.State == LinkState.Live);
            if (frame == null)
            {
                lastFrame = null;
                UpdateImage(null, -1);
                return;
            }
            if (!ReferenceEquals(frame, lastFrame))
            {
                lastFrame = frame;
                frameTime = Time.realtimeSinceStartupAsDouble;
            }
            var phase = frame.Snapshot.Phase;
            bool lobby = phase == RoomPhase.Lobby;
            bool results = phase == RoomPhase.Results;
            bool showingQuestion = !lobby && !results;
            heading.text = lobby ? "课堂候场" : results ? "课堂结算" : "课堂答题";
            progress.text = "座位 " + frame.Snapshot.SeatId + "     累计 " + frame.TotalScore + " 分" +
                (showingQuestion ? $"     第 {frame.QuestionNumber}/{frame.QuestionCount} 题" : "");
            prompt.text = results ? $"你的累计成绩\n{frame.TotalScore} 分" : lobby ?
                "老师将在电脑上开始课堂" : frame.Prompt;
            countdown.text = phase == RoomPhase.QuestionOpen && view.State == LinkState.Live ?
                TvScreenText.SecondsLeft(frame, (long)((Time.realtimeSinceStartupAsDouble - frameTime) * 1000)) + " 秒" : "";
            ready.gameObject.SetActive(lobby);
            ready.interactable = lobby && view.State == LinkState.Live && !frame.Ready && !readyBusy;
            ready.GetComponentInChildren<Text>().text = frame.Ready ? "已就绪" : "确认就绪";
            leave.gameObject.SetActive(lobby || results);
            if ((lobby || results) && !exitOverlay.gameObject.activeSelf)
                EnsureRoomButtonFocus();
            for (int i = 0; i < choices.Length; i++)
            {
                bool visible = showingQuestion && i < frame.ChoiceLabels.Count;
                var label = choices[i];
                label.transform.parent.gameObject.SetActive(visible);
                if (!visible) continue;
                var review = TvScreenText.ChoiceReview(frame, i);
                bool chosen = !frame.HasReview && connection.IsSelected(i);
                label.text = $"{i + 1}     {frame.ChoiceLabels[i]}" + review + (chosen ? "  ✓" : "");
                label.transform.parent.GetComponent<Image>().color = view.CanAnswer && view.Focus == i ? Focus :
                    chosen || (frame.HasReview && System.Linq.Enumerable.Contains(frame.CorrectChoiceIds, frame.Snapshot.ChoiceIds[i])) ?
                    Selected : Panel;
            }
            submitChoice.gameObject.SetActive(showingQuestion && frame.Snapshot.Multiple && view.CanAnswer);
            if (submitChoice.gameObject.activeSelf)
                submitChoice.GetComponent<Image>().color = view.Focus == frame.ChoiceLabels.Count ? Focus : Panel;
            UpdateImage(view.State == LinkState.Live && showingQuestion ? frame : null, view.Generation);
        }

        private void UpdateDuelFeedback(PlayerFrame frame, long generation, bool live)
        {
            var cue = duelCues.Observe(frame, generation, live);
            var text = TvScreenText.Stage(frame);
            stageStatus.text = text;
            bool visible = text.Length > 0;
            chargeGauge.gameObject.SetActive(visible);
            var now = Time.realtimeSinceStartupAsDouble;
            var snapshot = frame?.Snapshot;
            if (!live || snapshot?.Phase != RoomPhase.Reveal || pulseGeneration != generation ||
                pulseSnapshot?.RoomId != snapshot.RoomId || pulseSnapshot?.SeatId != snapshot.SeatId ||
                pulseSnapshot?.RoundId != snapshot.RoundId)
            {
                pulseEnd = 0;
                activePulse = StageCue.None;
                pulseSnapshot = null;
            }
            if (cue == StageCue.Hit || cue == StageCue.Ultimate)
            {
                activePulse = cue;
                pulseSnapshot = snapshot;
                pulseGeneration = generation;
                pulseEnd = now + (cue == StageCue.Ultimate ? .85 : .42);
            }
            stageStatus.color = Ink;
            if (!visible) return;
            var pulse = Mathf.Clamp01((float)((pulseEnd - now) / .85));
            var accent = activePulse == StageCue.Ultimate ? Focus : Selected;
            stageStatus.color = Color.Lerp(Ink, accent, pulse);
            for (int i = 0; i < chargeSegments.Length; i++)
            {
                var baseColor = i < frame.Charge ? Selected : Panel;
                chargeSegments[i].color = Color.Lerp(baseColor, accent, pulse);
            }
        }

        internal void ResetPilotRemote() => connection?.ResetKeys();

        internal void OnPilotAndroidKey(int code, bool down)
        {
            if (connection == null) return;
            var route = TvRemoteRouting.CaptureFor(connection.View.Frame?.Snapshot.Phase,
                exitOverlay.gameObject.activeSelf);
            if (route == TvRemoteCapture.BackOnly)
            {
                if (down && RemoteKeys.Translate(code) == RemoteKey.Back) HandleBack();
                return;
            }
            if (route == TvRemoteCapture.Classroom && connection.OnAndroidKey(code, down, 0))
                AskLeave();
        }

        private void HandleBack()
        {
            if (exitOverlay.gameObject.activeSelf) Stay();
            else if (connection != null) AskLeave();
        }

        private void EnsureRoomButtonFocus()
        {
            var events = EventSystem.current;
            if (events == null) return;
            var selected = events.currentSelectedGameObject;
            if (selected == leave.gameObject || (ready.isActiveAndEnabled && ready.interactable &&
                selected == ready.gameObject)) return;
            events.SetSelectedGameObject(ready.isActiveAndEnabled && ready.interactable
                ? ready.gameObject : leave.gameObject);
        }

        private void PollKeys()
        {
            foreach (var pair in PilotKeys)
            {
                if (Input.GetKeyUp(pair.key)) connection.OnAndroidKey(pair.android, false, 0);
                if (Input.GetKeyDown(pair.key) && connection.OnAndroidKey(pair.android, true, 0)) AskLeave();
            }
        }

        private async void FindRooms()
        {
            if (connection != null || discovery != null) return;
            HideRoomResults();
            error = "正在搜索本地课堂…";
            using (var cancel = new CancellationTokenSource())
            {
                discovery = cancel;
                try
                {
                    var rooms = await LanDiscovery.ListenAsync(cancel.Token);
                    if (this == null || discovery != cancel || cancel.IsCancellationRequested) return;
                    foundRooms = rooms;
                    searchExpires = Time.realtimeSinceStartupAsDouble + 12;
                    error = rooms.Count == 0 ? "没有收到房间广播，请手动填写老师电脑 IP" : "选中老师的电脑，再输入房间码";
                    for (var i = 0; i < foundButtons.Length; i++)
                    {
                        var button = foundButtons[i];
                        if (i >= rooms.Count) break;
                        var room = rooms[i];
                        button.GetComponentInChildren<Text>().text = $"{room.Address}:{room.PlayerPort}";
                        button.gameObject.SetActive(true);
                    }
                    if (rooms.Count > 0) EventSystem.current.SetSelectedGameObject(foundButtons[0].gameObject);
                }
                catch (OperationCanceledException) { }
                catch (System.Net.Sockets.SocketException)
                {
                    if (this != null && discovery == cancel) error = "无法搜索，请手动填写老师电脑 IP";
                }
                finally { if (discovery == cancel) discovery = null; }
            }
        }

        private void PickRoom(int index)
        {
            if (index >= foundRooms.Count) return;
            var room = foundRooms[index];
            hostField.text = room.Address.ToString();
            portField.text = room.PlayerPort.ToString(CultureInfo.InvariantCulture);
            HideRoomResults();
            EventSystem.current.SetSelectedGameObject(codeField.gameObject);
            codeField.ActivateInputField();
        }

        private void HideRoomResults()
        {
            foundRooms = Array.Empty<LanRoom>();
            foreach (var button in foundButtons)
            {
                if (EventSystem.current != null && EventSystem.current.currentSelectedGameObject == button.gameObject)
                    EventSystem.current.SetSelectedGameObject(search.gameObject);
                button.gameObject.SetActive(false);
            }
        }

        private async void Join()
        {
            if (connection != null) return;
            discovery?.Cancel();
            HideRoomResults();
            error = null;
            if (!int.TryParse(portField.text, NumberStyles.None, CultureInfo.InvariantCulture, out var port) ||
                codeField.text.Trim().Length != 12)
            {
                error = "请输入有效端口及老师提供的 12 位房间码";
                return;
            }
            HostTransport transport;
            try { transport = new HostTransport(hostField.text.Trim(), port); }
            catch (ArgumentException) { error = "请输入有效的老师电脑局域网 IPv4 地址和端口"; return; }
            using (transport)
            using (var roomStop = new CancellationTokenSource())
            {
                lifetime = roomStop;
                var joined = connection = new ClassroomConnection(transport);
                EventSystem.current.SetSelectedGameObject(null);
                try { await joined.RunAsync(codeField.text.Trim().ToUpperInvariant(), roomStop.Token); }
                catch (Exception)
                {
                    if (this != null && connection == joined) error = "课堂连接异常，请重新加入";
                }
                finally
                {
                    if (this != null && connection == joined)
                    {
                        if (!roomStop.IsCancellationRequested && error == null)
                            error = TvScreenText.Status(joined.View);
                        connection = null;
                        lifetime = null;
                        readyBusy = false;
                        exitOverlay.gameObject.SetActive(false);
                        joinPanel.gameObject.SetActive(true);
                        enter.interactable = true;
                        EventSystem.current.SetSelectedGameObject(enter.gameObject);
                        UpdateImage(null, -1);
                    }
                }
            }
        }

        private async void Ready()
        {
            if (readyBusy || connection == null || lifetime == null) return;
            var owner = connection;
            readyBusy = true;
            try { await owner.SetReadyAsync(true, lifetime.Token); }
            catch (Exception) { if (this != null && connection == owner) error = "暂时无法就绪，请重试"; }
            finally { if (this != null && connection == owner) readyBusy = false; }
        }

        private void AskLeave()
        {
            exitOverlay.gameObject.SetActive(true);
            EventSystem.current.SetSelectedGameObject(stay.gameObject);
        }

        private void Stay()
        {
            exitOverlay.gameObject.SetActive(false);
            connection?.ResetKeys();
            EventSystem.current.SetSelectedGameObject(null);
            var phase = connection?.View.Frame?.Snapshot.Phase;
            if (phase == RoomPhase.Lobby || phase == RoomPhase.Results)
                EnsureRoomButtonFocus();
        }

        private void Leave() => lifetime?.Cancel();

        private async void UpdateImage(PlayerFrame frame, long generation)
        {
            var id = frame?.Snapshot.ImageId == null ? null : frame.Snapshot.RoundId + "/" + frame.Snapshot.ImageId;
            if (id == requestedImage && generation == previousGeneration) return;
            requestedImage = id;
            previousGeneration = generation;
            imageLoad?.Cancel();
            imageLoad = null;
            ClearIllustration();
            if (id == null || lifetime == null || connection == null) return;
            using (var load = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token))
            {
                imageLoad = load;
                try
                {
                    var bytes = await connection.LoadImageAsync(frame, load.Token);
                    if (bytes == null || load.IsCancellationRequested || this == null || imageLoad != load) return;
                    var now = connection?.View;
                    if (now?.State != LinkState.Live || now.Generation != generation ||
                        now.Frame?.Snapshot.RoundId != frame.Snapshot.RoundId ||
                        now.Frame?.Snapshot.ImageId != frame.Snapshot.ImageId) return;
                    var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                    if (!ImageConversion.LoadImage(texture, bytes, markNonReadable: true)) { Destroy(texture); return; }
                    illustrationTexture = texture;
                    illustration.texture = texture;
                    imageFit.aspectRatio = (float)texture.width / texture.height;
                    illustration.gameObject.SetActive(true);
                }
                catch (Exception)
                {
                    if (this != null && imageLoad == load) ClearIllustration();
                }
                finally { if (imageLoad == load) imageLoad = null; }
            }
        }

        private static void HorizontalPair(Button left, Button right)
        {
            left.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnRight = right };
            right.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnLeft = left };
        }

        private void ClearIllustration()
        {
            if (illustration != null)
            {
                illustration.texture = null;
                illustration.gameObject.SetActive(false);
            }
            if (illustrationTexture != null) Destroy(illustrationTexture);
            illustrationTexture = null;
        }

        private void OnApplicationFocus(bool focused) { if (!focused) connection?.ResetKeys(); }

        private void OnDestroy()
        {
            lifetime?.Cancel();
            discovery?.Cancel();
            imageLoad?.Cancel();
            ClearIllustration();
            if (ownsFont && font != null) Destroy(font);
        }

        private void Build()
        {
            var canvas = new GameObject("Classroom canvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler),
                typeof(GraphicRaycaster));
            canvas.transform.SetParent(transform, false);
            canvas.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            var scaler = canvas.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;
            var root = canvas.GetComponent<RectTransform>();
            Layer(root, "Backdrop", 0, 0, 1, 1).gameObject.AddComponent<Image>().color = ThemeColor(theme.Backdrop);
            var inset = (1f - theme.TitleSafePercent / 100f) / 2f;
            var safe = Layer(root, "Title-safe region", inset, inset, 1f - inset, 1f - inset);
            joinPanel = Layer(safe, "Join", 0, .13f, 1, 1);
            Label(joinPanel, "Header", theme.DisplayName, 72, .02f, .76f, .98f, .98f);
            hostField = Field(joinPanel, "Host address", "老师电脑 IP", "", .02f, .56f, .65f, .69f);
            portField = Field(joinPanel, "Player port", "端口", "48110", .69f, .56f, .97f, .69f);
            codeField = Field(joinPanel, "Room code", "12 位房间码", "", .02f, .39f, .97f, .52f);
            enter = Action(joinPanel, "Enter room", "加入课堂", .02f, .23f, .37f, .36f, Join);
            search = Action(joinPanel, "Discover classroom", "搜索局域网", .55f, .23f, .97f, .36f, FindRooms);
            for (int i = 0; i < foundButtons.Length; i++)
            {
                var index = i;
                float x = .02f + i * .32f;
                foundButtons[i] = Action(joinPanel, "Found classroom " + (i + 1), "", x, .02f, x + .30f, .17f,
                    () => PickRoom(index));
                foundButtons[i].gameObject.SetActive(false);
            }
            gamePanel = Layer(safe, "Classroom", 0, .14f, 1, 1);
            heading = Label(gamePanel, "Stage", "", 58, 0, .84f, .49f, 1);
            progress = Label(gamePanel, "Score and progress", "", 30, 0, .73f, .52f, .85f);
            countdown = Label(gamePanel, "Countdown", "", 40, .78f, .86f, 1, 1);
            stageStatus = Label(gamePanel, "Duel feedback", "", 32, .53f, .76f, 1, .85f);
            stageStatus.alignment = TextAnchor.MiddleRight;
            chargeGauge = Layer(gamePanel, "Duel charge gauge", .79f, .739f, 1, .754f);
            for (int i = 0; i < chargeSegments.Length; i++)
            {
                chargeSegments[i] = Layer(chargeGauge, "Charge slot " + (i + 1),
                    i / 3f, 0, (i + .90f) / 3f, 1).gameObject.AddComponent<Image>();
                chargeSegments[i].raycastTarget = false;
            }
            prompt = Label(gamePanel, "Question", "", 46, 0, .55f, 1, .73f);
            var artBox = Layer(gamePanel, "Image bounds", 0, .03f, .46f, .54f);
            illustration = Layer(artBox, "Question image", 0, 0, 1, 1).gameObject.AddComponent<RawImage>();
            illustration.raycastTarget = false;
            imageFit = illustration.gameObject.AddComponent<AspectRatioFitter>();
            imageFit.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
            illustration.gameObject.SetActive(false);
            for (int i = 0; i < choices.Length; i++)
            {
                float top = .55f - .105f * i;
                var row = Layer(gamePanel, "Choice " + (i + 1), .49f, top - .09f, 1, top);
                row.gameObject.AddComponent<Image>().color = Panel;
                choices[i] = Label(row, "Label", "", 35, .05f, 0, .96f, 1);
            }
            submitChoice = Action(gamePanel, "Submit highlight", "确认交卷", .60f, .02f, 1, .11f, null);
            submitChoice.interactable = false; // highlight tracks model focus; never submits via pointer twice.
            submitChoice.transition = Selectable.Transition.None;
            ready = Action(gamePanel, "Ready", "确认就绪", .02f, .20f, .36f, .38f, Ready);
            leave = Action(gamePanel, "Leave", "离开课堂", .69f, .22f, 1, .38f, AskLeave);
            connectionStatus = Label(safe, "Status strip", "", 34, .01f, 0, .99f, .13f);
            exitOverlay = Layer(safe, "Modal blocker", 0, 0, 1, 1);
            exitOverlay.gameObject.AddComponent<Image>().color = new Color32(6, 10, 19, 210);
            exitPanel = Layer(exitOverlay, "Leave confirmation", .17f, .25f, .83f, .76f);
            exitPanel.gameObject.AddComponent<Image>().color = Panel;
            Label(exitPanel, "Question", "离开当前课堂？", 50, .08f, .52f, .94f, .92f);
            stay = Action(exitPanel, "Stay", "继续课堂", .08f, .16f, .46f, .43f, Stay);
            leaveConfirm = Action(exitPanel, "Leave now", "确认离开", .55f, .16f, .92f, .43f, Leave);
            HorizontalPair(ready, leave);
            HorizontalPair(stay, leaveConfirm);
            stay.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnRight = leaveConfirm };
            leaveConfirm.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnLeft = stay };
            exitOverlay.gameObject.SetActive(false);
            gamePanel.gameObject.SetActive(false);
        }

        private static RectTransform Layer(RectTransform parent, string name, float x, float y, float right, float top)
        {
            var node = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
            node.SetParent(parent, false);
            node.anchorMin = new Vector2(x, y);
            node.anchorMax = new Vector2(right, top);
            node.offsetMin = Vector2.zero;
            node.offsetMax = Vector2.zero;
            return node;
        }

        private Text Label(RectTransform parent, string name, string value, int size, float x, float y, float right, float top)
        {
            var label = Layer(parent, name, x, y, right, top).gameObject.AddComponent<Text>();
            label.font = font;
            label.fontSize = size;
            label.color = Ink;
            label.text = value;
            label.alignment = TextAnchor.MiddleLeft;
            label.supportRichText = false;
            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = Math.Min(26, size);
            label.resizeTextMaxSize = size;
            label.raycastTarget = false;
            return label;
        }

        private InputField Field(RectTransform parent, string name, string hint, string initial, float x, float y, float right, float top)
        {
            var node = Layer(parent, name, x, y, right, top);
            var background = node.gameObject.AddComponent<Image>();
            background.color = Panel;
            var control = node.gameObject.AddComponent<InputField>();
            control.targetGraphic = background;
            control.textComponent = Label(node, "Value", "", 40, .04f, .05f, .98f, .95f);
            control.placeholder = Label(node, "Hint", hint, 34, .04f, .05f, .98f, .95f);
            control.text = initial;
            control.characterLimit = 15;
            return control;
        }

        private Button Action(RectTransform parent, string name, string caption, float x, float y, float right, float top,
            UnityEngine.Events.UnityAction pressed)
        {
            var node = Layer(parent, name, x, y, right, top);
            var background = node.gameObject.AddComponent<Image>();
            background.color = Panel;
            var button = node.gameObject.AddComponent<Button>();
            button.targetGraphic = background;
            var style = button.colors;
            style.highlightedColor = Color.white;
            style.selectedColor = new Color32(147, 238, 255, 255);
            button.colors = style;
            Label(node, "Label", caption, 37, .08f, 0, .95f, 1);
            if (pressed != null) button.onClick.AddListener(pressed);
            return button;
        }
    }
}
