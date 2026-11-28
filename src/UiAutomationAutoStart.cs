using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;

namespace GameLauncherCleanup
{
    internal sealed class UiaAutoStartController
    {
        private const int SearchTimeoutMilliseconds = 120000;
        // The launcher UI can become ready between one-second polls. Keep the
        // two-observation stability guard, but reduce avoidable detection lag.
        private const int PollMilliseconds = 250;

        private readonly Profile profile;
        private readonly LogWriter logger;
        private volatile bool cancellationRequested;
        private Thread worker;

        public UiaAutoStartController(Profile profile, LogWriter logger)
        {
            this.profile = profile;
            this.logger = logger;
        }

        public void Start()
        {
            try
            {
                logger.Info(profile.Name, "AUTO_START_SEARCH_STARTED");
                worker = new Thread(Run);
                worker.IsBackground = true;
                worker.Name = "GameLauncherCleanup.UIA." + profile.Name;
                worker.SetApartmentState(ApartmentState.MTA);
                worker.Start();
            }
            catch
            {
                logger.Error(profile.Name, "AUTO_START_FALLBACK");
            }
        }

        public void Cancel()
        {
            cancellationRequested = true;
        }

        private void Run()
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(SearchTimeoutMilliseconds);
            UiAutomationStartSpec spec = UiAutomationStartSpec.ForProfile(profile);
            UiAutomationStartCandidate previousCandidate = null;

            while (!cancellationRequested && DateTime.UtcNow < deadline)
            {
                if (ProcessInspector.FindByPath(profile.GamePath).Count > 0)
                {
                    logger.Info(profile.Name, "AUTO_START_CANCELLED_GAME_STARTED");
                    return;
                }

                UiAutomationStartCandidate candidate;
                UiAutomationFindResult result;
                try
                {
                    result = UiAutomationSelector.TryFind(spec, out candidate);
                }
                catch
                {
                    logger.Error(profile.Name, "AUTO_START_FALLBACK");
                    return;
                }

                if (result == UiAutomationFindResult.Ready)
                {
                    if (previousCandidate == null || !previousCandidate.HasSameGeometry(candidate))
                    {
                        previousCandidate = candidate;
                        Thread.Sleep(PollMilliseconds);
                        continue;
                    }

                    previousCandidate = null;
                    if (cancellationRequested || ProcessInspector.FindByPath(profile.GamePath).Count > 0)
                    {
                        logger.Info(profile.Name, "AUTO_START_CANCELLED_GAME_STARTED");
                        return;
                    }

                    logger.Info(profile.Name, "AUTO_START_READY");
                    logger.Info(profile.Name, "AUTO_START_REQUESTED");
                    try
                    {
                        // This controller is deliberately one-shot. There is no retry after Invoke.
                        candidate.Invoke();
                        logger.Info(profile.Name, "AUTO_START_INVOKE_RETURNED");
                    }
                    catch
                    {
                        logger.Error(profile.Name, "AUTO_START_INVOKE_FAILED");
                    }
                    return;
                }

                if (result == UiAutomationFindResult.Ambiguous || result == UiAutomationFindResult.Error)
                {
                    logger.Info(profile.Name, "AUTO_START_FALLBACK");
                    return;
                }

                previousCandidate = null;
                Thread.Sleep(PollMilliseconds);
            }

            if (!cancellationRequested)
            {
                logger.Info(profile.Name, "AUTO_START_TIMEOUT");
            }
        }
    }

    internal enum UiAutomationFindResult
    {
        NotReady,
        Ready,
        Ambiguous,
        Error
    }

    internal sealed class UiAutomationStartSpec
    {
        public string LauncherPath { get; private set; }
        public string WindowTitle { get; private set; }

        private UiAutomationStartSpec(string launcherPath, string windowTitle)
        {
            LauncherPath = launcherPath;
            WindowTitle = windowTitle;
        }

        public static UiAutomationStartSpec ForProfile(Profile profile)
        {
            if (String.Equals(profile.Name, "bluearchive", StringComparison.OrdinalIgnoreCase))
            {
                return new UiAutomationStartSpec(profile.LauncherPath, "ブルアカ");
            }
            if (String.Equals(profile.Name, "arknights", StringComparison.OrdinalIgnoreCase))
            {
                return new UiAutomationStartSpec(profile.LauncherPath, "アークナイツ");
            }
            throw new InvalidOperationException("UIA自動開始の対象外プロファイルです。");
        }
    }

    internal static class UiAutomationSelector
    {
        private const int MaxDepth = 12;
        private const int MaxElements = 500;
        private const double ExpectedButtonWidth = 264.0;
        private const double ExpectedButtonHeight = 72.0;
        private const double SizeTolerance = 2.0;

        public static UiAutomationFindResult TryFind(
            UiAutomationStartSpec spec,
            out UiAutomationStartCandidate selected)
        {
            selected = null;

            WindowTarget target;
            UiAutomationFindResult windowResult = FindTargetWindow(spec, out target);
            if (windowResult != UiAutomationFindResult.Ready)
            {
                return windowResult;
            }

            AutomationElement root;
            System.Windows.Rect rootRect;
            try
            {
                root = AutomationElement.FromHandle(target.Hwnd);
                rootRect = root.Current.BoundingRectangle;
            }
            catch
            {
                return UiAutomationFindResult.Error;
            }

            List<UiAutomationStartCandidate> rawCandidates = ScanControlView(root, rootRect);
            List<UiAutomationStartCandidate> candidates = CollapseDuplicates(rawCandidates);
            if (candidates.Count == 0 || candidates.Count == 1)
            {
                return UiAutomationFindResult.NotReady;
            }
            if (candidates.Count != 2)
            {
                return UiAutomationFindResult.Ambiguous;
            }

            candidates.Sort(delegate(UiAutomationStartCandidate left, UiAutomationStartCandidate right)
            {
                return left.Rect.X.CompareTo(right.Rect.X);
            });

            UiAutomationStartCandidate leftCandidate = candidates[0];
            UiAutomationStartCandidate rightCandidate = candidates[1];
            if (Math.Abs(leftCandidate.Rect.Y - rightCandidate.Rect.Y) > SizeTolerance ||
                rightCandidate.Rect.X <= leftCandidate.Rect.X)
            {
                return UiAutomationFindResult.Ambiguous;
            }

            selected = rightCandidate;
            return UiAutomationFindResult.Ready;
        }

        private static UiAutomationFindResult FindTargetWindow(
            UiAutomationStartSpec spec,
            out WindowTarget target)
        {
            target = null;
            List<ProcessInfo> processes = ProcessInspector.FindByPath(spec.LauncherPath);
            List<WindowTarget> targets = new List<WindowTarget>();

            for (int i = 0; i < processes.Count; i++)
            {
                List<IntPtr> windows = EnumerateTopLevelWindows(processes[i].Id);
                for (int w = 0; w < windows.Count; w++)
                {
                    IntPtr hwnd = windows[w];
                    if (IsWindowVisible(hwnd) &&
                        String.Equals(GetWindowText(hwnd), spec.WindowTitle, StringComparison.Ordinal))
                    {
                        targets.Add(new WindowTarget(processes[i].Id, hwnd));
                    }
                }
            }

            if (targets.Count == 0)
            {
                return UiAutomationFindResult.NotReady;
            }
            if (targets.Count != 1)
            {
                return UiAutomationFindResult.Ambiguous;
            }

            target = targets[0];
            return UiAutomationFindResult.Ready;
        }

        private static List<UiAutomationStartCandidate> ScanControlView(
            AutomationElement root,
            System.Windows.Rect rootRect)
        {
            List<UiAutomationStartCandidate> candidates = new List<UiAutomationStartCandidate>();
            Queue<TreeNode> queue = new Queue<TreeNode>();
            queue.Enqueue(new TreeNode(root, 0, -1));
            int index = 0;

            while (queue.Count > 0 && index < MaxElements)
            {
                TreeNode node = queue.Dequeue();
                try
                {
                    ControlType controlType = node.Element.Current.ControlType;
                    bool enabled = ReadBool(node.Element, AutomationElement.IsEnabledProperty);
                    bool offscreen = ReadBool(node.Element, AutomationElement.IsOffscreenProperty);
                    System.Windows.Rect rect = node.Element.Current.BoundingRectangle;
                    object pattern;
                    bool hasInvoke = node.Element.TryGetCurrentPattern(InvokePattern.Pattern, out pattern);
                    bool isImage = controlType == ControlType.Image;
                    bool sizeMatches = NearlyEqual(rect.Width, ExpectedButtonWidth) &&
                        NearlyEqual(rect.Height, ExpectedButtonHeight);
                    bool inBottomBand = IsValidRect(rootRect) && IsValidRect(rect) &&
                        rect.Y >= rootRect.Y + rootRect.Height - 150.0 &&
                        rect.Y + rect.Height <= rootRect.Y + rootRect.Height + 2.0;

                    if (hasInvoke && isImage && enabled && !offscreen && sizeMatches && inBottomBand)
                    {
                        candidates.Add(new UiAutomationStartCandidate(node.Element, index, rect));
                    }
                }
                catch
                {
                    // A transient UIA provider error makes this scan incomplete; the caller will poll again.
                }

                int thisIndex = index++;
                if (node.Depth >= MaxDepth)
                {
                    continue;
                }

                try
                {
                    AutomationElement child = TreeWalker.ControlViewWalker.GetFirstChild(node.Element);
                    while (child != null && queue.Count + index < MaxElements)
                    {
                        queue.Enqueue(new TreeNode(child, node.Depth + 1, thisIndex));
                        child = TreeWalker.ControlViewWalker.GetNextSibling(child);
                    }
                }
                catch
                {
                    // The next polling pass may get a complete provider tree.
                }
            }

            return candidates;
        }

        private static List<UiAutomationStartCandidate> CollapseDuplicates(
            List<UiAutomationStartCandidate> candidates)
        {
            List<UiAutomationStartCandidate> unique = new List<UiAutomationStartCandidate>();
            for (int i = 0; i < candidates.Count; i++)
            {
                UiAutomationStartCandidate candidate = candidates[i];
                bool duplicate = false;
                for (int u = 0; u < unique.Count; u++)
                {
                    UiAutomationStartCandidate existing = unique[u];
                    if (NearlyEqual(existing.Rect.X, candidate.Rect.X) &&
                        NearlyEqual(existing.Rect.Y, candidate.Rect.Y) &&
                        NearlyEqual(existing.Rect.Width, candidate.Rect.Width) &&
                        NearlyEqual(existing.Rect.Height, candidate.Rect.Height))
                    {
                        duplicate = true;
                        break;
                    }
                }
                if (!duplicate)
                {
                    unique.Add(candidate);
                }
            }
            return unique;
        }

        private static bool NearlyEqual(double value, double expected)
        {
            return !Double.IsNaN(value) && !Double.IsInfinity(value) &&
                Math.Abs(value - expected) <= SizeTolerance;
        }

        private static bool IsValidRect(System.Windows.Rect rect)
        {
            return !Double.IsNaN(rect.X) && !Double.IsNaN(rect.Y) &&
                !Double.IsNaN(rect.Width) && !Double.IsNaN(rect.Height) &&
                !Double.IsInfinity(rect.X) && !Double.IsInfinity(rect.Y) &&
                !Double.IsInfinity(rect.Width) && !Double.IsInfinity(rect.Height) &&
                rect.Width >= 0 && rect.Height >= 0;
        }

        private static bool ReadBool(AutomationElement element, AutomationProperty property)
        {
            try
            {
                object value = element.GetCurrentPropertyValue(property, true);
                return value is bool && (bool)value;
            }
            catch
            {
                return false;
            }
        }

        private static List<IntPtr> EnumerateTopLevelWindows(int processId)
        {
            List<IntPtr> result = new List<IntPtr>();
            EnumWindows(delegate(IntPtr hwnd, IntPtr parameter)
            {
                uint windowProcessId;
                GetWindowThreadProcessId(hwnd, out windowProcessId);
                if (windowProcessId == processId)
                {
                    result.Add(hwnd);
                }
                return true;
            }, IntPtr.Zero);
            return result;
        }

        private static string GetWindowText(IntPtr hwnd)
        {
            int length = GetWindowTextLength(hwnd);
            System.Text.StringBuilder builder = new System.Text.StringBuilder(length + 1);
            GetWindowTextNative(hwnd, builder, builder.Capacity);
            return builder.ToString();
        }

        private sealed class TreeNode
        {
            public readonly AutomationElement Element;
            public readonly int Depth;
            public readonly int ParentIndex;

            public TreeNode(AutomationElement element, int depth, int parentIndex)
            {
                Element = element;
                Depth = depth;
                ParentIndex = parentIndex;
            }
        }

        private sealed class WindowTarget
        {
            public readonly int ProcessId;
            public readonly IntPtr Hwnd;

            public WindowTarget(int processId, IntPtr hwnd)
            {
                ProcessId = processId;
                Hwnd = hwnd;
            }
        }

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetWindowText")]
        private static extern int GetWindowTextNative(IntPtr hwnd, System.Text.StringBuilder text, int count);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLength(IntPtr hwnd);

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    }

    internal sealed class UiAutomationStartCandidate
    {
        private readonly AutomationElement element;

        public int Index { get; private set; }
        public System.Windows.Rect Rect { get; private set; }

        public UiAutomationStartCandidate(AutomationElement element, int index, System.Windows.Rect rect)
        {
            this.element = element;
            Index = index;
            Rect = rect;
        }

        public bool HasSameGeometry(UiAutomationStartCandidate other)
        {
            if (other == null)
            {
                return false;
            }
            return NearlyEqual(Rect.X, other.Rect.X) &&
                NearlyEqual(Rect.Y, other.Rect.Y) &&
                NearlyEqual(Rect.Width, other.Rect.Width) &&
                NearlyEqual(Rect.Height, other.Rect.Height);
        }

        private static bool NearlyEqual(double left, double right)
        {
            return !Double.IsNaN(left) && !Double.IsNaN(right) &&
                !Double.IsInfinity(left) && !Double.IsInfinity(right) &&
                Math.Abs(left - right) <= 2.0;
        }

        public void Invoke()
        {
            object pattern;
            if (!element.TryGetCurrentPattern(InvokePattern.Pattern, out pattern))
            {
                throw new InvalidOperationException("開始候補にInvokePatternがありません。");
            }
            ((InvokePattern)pattern).Invoke();
        }
    }
}
