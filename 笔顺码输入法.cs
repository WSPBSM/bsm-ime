using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using System.Drawing;

namespace 笔顺码输入法
{
    class Program
    {
        // Windows API - 键盘钩子
        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, int dwExtraInfo);

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int VK_NUMLOCK = 0x90;
        private const int VK_RETURN = 0x0D;
        private const int VK_DECIMAL = 0x6E;  // 小键盘.
        private const int VK_ADD = 0x6B;      // 小键盘+
        private const int VK_SUBTRACT = 0x6D; // 小键盘-
        private const int VK_MULTIPLY = 0x6A; // 小键盘*

        private static IntPtr _hookID = IntPtr.Zero;
        private static LowLevelKeyboardProc _proc = HookCallback;

        // 输入法状态
        private static bool IME_Enabled = false;
        private static string IME_Buffer = "";
        private static bool IME_Selecting = false;
        private static List<string> IME_Candidates = new List<string>();
        private static Dictionary<string, List<string>> CodeTable = new Dictionary<string, List<string>>();

        // GUI
        private static Form BufferForm;
        private static Label BufferLabel;
        private static Form CandidateForm;
        private static Label CandidateLabel;

        // 系统托盘
        private static NotifyIcon TrayIcon;

        [STAThread]
        static void Main()
        {
            Console.WriteLine("========================================");
            Console.WriteLine("笔顺码输入法 - C#版本");
            Console.WriteLine("作者: 王颂平老师");
            Console.WriteLine("========================================");
            Console.WriteLine();

            // 加载码表
            LoadCodeTable();
            Console.WriteLine("按 Num Lock 激活输入法");
            Console.WriteLine();

            // 创建GUI
            CreateBufferWindow();
            CreateCandidateWindow();
            CreateTrayIcon();

            // 安装键盘钩子
            _hookID = SetHook(_proc);

            Console.WriteLine("输入法已启动，按 Ctrl+C 或右键托盘图标退出");
            Console.WriteLine();

            // 消息循环
            Application.Run();

            // 卸载钩子
            UnhookWindowsHookEx(_hookID);
        }

        private static IntPtr SetHook(LowLevelKeyboardProc proc)
        {
            using (System.Diagnostics.Process curProcess = System.Diagnostics.Process.GetCurrentProcess())
            using (System.Diagnostics.ProcessModule curModule = curProcess.MainModule)
            {
                return SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(curModule.ModuleName), 0);
            }
        }

        private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && wParam == (IntPtr)WM_KEYDOWN)
            {
                int vkCode = Marshal.ReadInt32(lParam);
                bool handled = ProcessKey(vkCode);
                if (handled)
                    return (IntPtr)1; // 阻止按键传递
            }
            return CallNextHookEx(_hookID, nCode, wParam, lParam);
        }

        private static bool ProcessKey(int vkCode)
        {
            // Num Lock 切换输入法
            if (vkCode == VK_NUMLOCK)
            {
                IME_Enabled = !IME_Enabled;
                if (IME_Enabled)
                {
                    Console.WriteLine("笔顺码输入法: 已激活");
                    IME_Buffer = "";
                    IME_Selecting = false;
                    IME_Candidates.Clear();
                }
                else
                {
                    Console.WriteLine("笔顺码输入法: 已关闭");
                    IME_Buffer = "";
                    IME_Selecting = false;
                    HideBuffer();
                    HideCandidates();
                }
                UpdateTrayIcon();
                return true;
            }

            if (!IME_Enabled)
                return false;

            // 小键盘数字 0-9
            if (vkCode >= 0x60 && vkCode <= 0x69) // NumPad 0-9
            {
                string num = (vkCode - 0x60).ToString();
                ProcessCode(num);
                return true;
            }

            // 小键盘回车
            if (vkCode == VK_RETURN || vkCode == 0x0D)
            {
                ProcessEnter();
                return true;
            }

            // 小键盘.
            if (vkCode == VK_DECIMAL || vkCode == 0x6E)
            {
                ProcessDot();
                return true;
            }

            // 小键盘+
            if (vkCode == VK_ADD || vkCode == 0x6B)
            {
                ProcessDelete(true);
                return true;
            }

            // 小键盘-
            if (vkCode == VK_SUBTRACT || vkCode == 0x6D)
            {
                ProcessDelete(false);
                return true;
            }

            // 小键盘*
            if (vkCode == VK_MULTIPLY || vkCode == 0x6A)
            {
                ProcessStar();
                return true;
            }

            // 选字数字 1-9（仅在选字模式下）
            if (IME_Selecting && vkCode >= 0x31 && vkCode <= 0x39) // 主键盘 1-9
            {
                ProcessSelect(vkCode - 0x30);
                return true;
            }
            if (IME_Selecting && vkCode >= 0x61 && vkCode <= 0x69) // 小键盘 1-9
            {
                ProcessSelect(vkCode - 0x60);
                return true;
            }

            return false;
        }

        // ============================================
        // 码表加载
        // ============================================
        private static void LoadCodeTable()
        {
            string exePath = System.Reflection.Assembly.GetExecutingAssembly().Location;
            string exeDir = Path.GetDirectoryName(exePath);
            string iniFile = Path.Combine(exeDir, "笔顺码_码表.ini");

            if (!File.Exists(iniFile))
            {
                Console.WriteLine("错误: 找不到码表文件 " + iniFile);
                Console.WriteLine("请将码表文件放在程序同目录下");
                Environment.Exit(1);
            }

            foreach (string line in File.ReadAllLines(iniFile, Encoding.UTF8))
            {
                string trimmed = line.Trim();
                if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith(";") || trimmed == "[CodeTable]")
                    continue;

                int pos = trimmed.IndexOf('=');
                if (pos > 0)
                {
                    string code = trimmed.Substring(0, pos).Trim();
                    string chars = trimmed.Substring(pos + 1).Trim();

                    if (!string.IsNullOrEmpty(code) && !string.IsNullOrEmpty(chars))
                    {
                        List<string> charList = chars.Split(',').Select(c => c.Trim()).Where(c => !string.IsNullOrEmpty(c)).ToList();
                        CodeTable[code] = charList;
                    }
                }
            }

            Console.WriteLine("码表加载完成: " + CodeTable.Count + " 个编码");
        }

        // ============================================
        // 核心功能
        // ============================================
        private static bool MatchWildcard(string pattern, string code)
        {
            if (!pattern.Contains("*"))
                return pattern == code;

            string regex = "^" + Regex.Escape(pattern).Replace("\*", ".*") + "$";
            return Regex.IsMatch(code, regex);
        }

        private static List<string> FindMatches(string code)
        {
            if (CodeTable.ContainsKey(code))
                return new List<string>(CodeTable[code]);

            if (code.Contains("*"))
            {
                List<string> matches = new List<string>();
                int starCount = code.Count(c => c == '*');

                if (starCount >= 6 && code.Length == 6)
                    return matches;

                foreach (var kvp in CodeTable)
                {
                    if (MatchWildcard(code, kvp.Key))
                    {
                        foreach (string ch in kvp.Value)
                        {
                            if (!matches.Contains(ch))
                                matches.Add(ch);
                        }
                    }
                }
                return matches;
            }

            return new List<string>();
        }

        // ============================================
        // GUI窗口
        // ============================================
        private static void CreateBufferWindow()
        {
            BufferForm = new Form();
            BufferForm.FormBorderStyle = FormBorderStyle.None;
            BufferForm.ShowInTaskbar = false;
            BufferForm.StartPosition = FormStartPosition.Manual;
            BufferForm.Size = new Size(150, 40);
            BufferForm.BackColor = Color.White;
            BufferForm.TopMost = true;
            BufferForm.Opacity = 0.9;

            BufferLabel = new Label();
            BufferLabel.Dock = DockStyle.Fill;
            BufferLabel.TextAlign = ContentAlignment.MiddleCenter;
            BufferLabel.Font = new Font("Microsoft YaHei", 16, FontStyle.Bold);
            BufferLabel.ForeColor = Color.Blue;
            BufferLabel.BackColor = Color.White;
            BufferLabel.BorderStyle = BorderStyle.FixedSingle;

            BufferForm.Controls.Add(BufferLabel);
        }

        private static void CreateCandidateWindow()
        {
            CandidateForm = new Form();
            CandidateForm.FormBorderStyle = FormBorderStyle.None;
            CandidateForm.ShowInTaskbar = false;
            CandidateForm.StartPosition = FormStartPosition.Manual;
            CandidateForm.BackColor = Color.FromArgb(255, 255, 224); // 浅黄色
            CandidateForm.TopMost = true;
            CandidateForm.Opacity = 0.95;

            CandidateLabel = new Label();
            CandidateLabel.Dock = DockStyle.Fill;
            CandidateLabel.TextAlign = ContentAlignment.MiddleLeft;
            CandidateLabel.Font = new Font("Microsoft YaHei", 14);
            CandidateLabel.BackColor = Color.FromArgb(255, 255, 224);
            CandidateLabel.BorderStyle = BorderStyle.FixedSingle;
            CandidateLabel.Padding = new Padding(5);

            CandidateForm.Controls.Add(CandidateLabel);
        }

        private static void ShowBuffer()
        {
            HideBuffer();

            if (string.IsNullOrEmpty(IME_Buffer))
                return;

            BufferLabel.Text = IME_Buffer;

            // 获取光标位置
            Point cursorPos = Cursor.Position;
            BufferForm.Location = new Point(cursorPos.X, cursorPos.Y - 50);
            BufferForm.Show();
        }

        private static void HideBuffer()
        {
            if (BufferForm.Visible)
                BufferForm.Hide();
        }

        private static void ShowCandidates(List<string> candidates)
        {
            HideCandidates();

            if (candidates == null || candidates.Count == 0)
                return;

            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < candidates.Count; i++)
            {
                if (i > 0) sb.Append("  ");
                sb.Append($".{i + 1}={candidates[i]}");
            }

            CandidateLabel.Text = sb.ToString();

            int width = Math.Min(sb.Length * 15 + 20, 600);
            CandidateForm.Size = new Size(width, 40);

            Point cursorPos = Cursor.Position;
            CandidateForm.Location = new Point(cursorPos.X, cursorPos.Y + 30);
            CandidateForm.Show();
        }

        private static void HideCandidates()
        {
            if (CandidateForm.Visible)
                CandidateForm.Hide();
        }

        // ============================================
        // 系统托盘
        // ============================================
        private static void CreateTrayIcon()
        {
            TrayIcon = new NotifyIcon();
            TrayIcon.Text = "笔顺码输入法 - 关闭";
            TrayIcon.Icon = CreateIcon(false);
            TrayIcon.Visible = true;

            ContextMenu menu = new ContextMenu();
            menu.MenuItems.Add("激活/关闭", (s, e) => ToggleIME());
            menu.MenuItems.Add("关于", (s, e) => ShowAbout());
            menu.MenuItems.Add("-");
            menu.MenuItems.Add("退出", (s, e) => ExitIME());

            TrayIcon.ContextMenu = menu;
        }

        private static Icon CreateIcon(bool active)
        {
            Bitmap bmp = new Bitmap(64, 64);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                Color bgColor = active ? Color.FromArgb(0, 170, 0) : Color.FromArgb(136, 136, 136);
                g.Clear(bgColor);

                using (Font font = new Font("Microsoft YaHei", 20, FontStyle.Bold))
                using (Brush brush = new SolidBrush(Color.White))
                {
                    g.DrawString("笔", font, brush, 8, 5);
                    g.DrawString("顺", font, brush, 10, 32);
                }
            }
            return Icon.FromHandle(bmp.GetHicon());
        }

        private static void UpdateTrayIcon()
        {
            TrayIcon.Icon = CreateIcon(IME_Enabled);
            TrayIcon.Text = IME_Enabled ? "笔顺码输入法 - 激活" : "笔顺码输入法 - 关闭";
        }

        private static void ToggleIME()
        {
            IME_Enabled = !IME_Enabled;
            if (IME_Enabled)
            {
                Console.WriteLine("笔顺码输入法: 已激活");
                IME_Buffer = "";
                IME_Selecting = false;
                IME_Candidates.Clear();
            }
            else
            {
                Console.WriteLine("笔顺码输入法: 已关闭");
                IME_Buffer = "";
                IME_Selecting = false;
                HideBuffer();
                HideCandidates();
            }
            UpdateTrayIcon();
        }

        private static void ShowAbout()
        {
            MessageBox.Show(
                "笔顺码输入法 v1.0

" +
                "作者: 王颂平老师

" +
                "编码规则:
" +
                "  横1竖2撇是3
" +
                "  点捺为4顺折5
" +
                "  逆折为6叉为7
" +
                "  八8交9口为0

" +
                "操作说明:
" +
                "  Num Lock - 开关输入法
" +
                "  小键盘数字 - 输入编码
" +
                "  小键盘* - 通配符
" +
                "  小键盘回车 - 无重码上字
" +
                "  小键盘. - 有重码时进入选字
" +
                "  数字1-9 - 选字(按.后)
" +
                "  小键盘+ - 整行删除编码
" +
                "  小键盘- - 逐个删除编码",
                "关于",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information
            );
        }

        private static void ExitIME()
        {
            TrayIcon.Visible = false;
            Application.Exit();
        }

        // ============================================
        // 输入处理
        // ============================================
        private static void CommitText(string text)
        {
            IME_Buffer = "";
            IME_Selecting = false;
            IME_Candidates.Clear();
            HideBuffer();
            HideCandidates();

            // 发送汉字
            SendKeys.SendWait(text);
        }

        private static void ProcessCode(string key)
        {
            if (IME_Selecting)
                IME_Selecting = false;

            IME_Buffer += key;
            ShowBuffer();

            List<string> matches = FindMatches(IME_Buffer);

            if (matches.Count == 0)
                return;

            if (matches.Count == 1)
            {
                HideCandidates();
                return;
            }

            IME_Candidates = matches;
            ShowCandidates(matches);
        }

        private static void ProcessStar()
        {
            if (IME_Selecting)
                IME_Selecting = false;

            IME_Buffer += "*";
            ShowBuffer();

            List<string> matches = FindMatches(IME_Buffer);

            if (matches.Count == 0)
                return;

            if (matches.Count == 1)
            {
                HideCandidates();
                return;
            }

            IME_Candidates = matches;
            ShowCandidates(matches);
        }

        private static void ProcessEnter()
        {
            if (IME_Selecting)
            {
                IME_Selecting = false;
                IME_Buffer = "";
                HideBuffer();
                HideCandidates();
                return;
            }

            if (string.IsNullOrEmpty(IME_Buffer))
                return;

            List<string> matches = FindMatches(IME_Buffer);

            if (matches.Count == 1)
            {
                CommitText(matches[0]);
            }
            else if (matches.Count > 1)
            {
                IME_Candidates = matches;
                ShowCandidates(matches);
            }
            else
            {
                IME_Buffer = "";
                HideBuffer();
            }
        }

        private static void ProcessDot()
        {
            if (string.IsNullOrEmpty(IME_Buffer))
                return;

            List<string> matches = FindMatches(IME_Buffer);

            if (matches.Count > 1)
            {
                IME_Selecting = true;
                IME_Candidates = matches;
                ShowCandidates(matches);
            }
        }

        private static void ProcessSelect(int num)
        {
            if (!IME_Selecting)
                return;

            List<string> matches = FindMatches(IME_Buffer);

            if (num >= 1 && num <= matches.Count)
            {
                CommitText(matches[num - 1]);
            }
        }

        private static void ProcessDelete(bool allDelete)
        {
            IME_Selecting = false;

            if (allDelete || string.IsNullOrEmpty(IME_Buffer))
            {
                IME_Buffer = "";
                HideBuffer();
                HideCandidates();
            }
            else
            {
                IME_Buffer = IME_Buffer.Substring(0, IME_Buffer.Length - 1);

                if (string.IsNullOrEmpty(IME_Buffer))
                {
                    HideBuffer();
                    HideCandidates();
                }
                else
                {
                    ShowBuffer();
                    List<string> matches = FindMatches(IME_Buffer);
                    if (matches.Count > 1)
                    {
                        IME_Candidates = matches;
                        ShowCandidates(matches);
                    }
                    else
                    {
                        HideCandidates();
                    }
                }
            }
        }
    }
}
