using System;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;

namespace Glance
{
    static class Program
    {
        public const string ShowEventName = @"Local\DovleGlanceMetricsShow";

        [STAThread]
        static void Main(string[] args)
        {
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (string.Equals(args[i], "--cleanup", StringComparison.OrdinalIgnoreCase))
                    {
                        try { Autostart.RunTaskScript(true); } catch { }
                        try { Autostart.RemoveRunKey(); } catch { }
                        return;
                    }
                }
            }

            bool createdNew;
            using (Mutex mutex = new Mutex(true, AppMeta.MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    try
                    {
                        EventWaitHandle showEvt;
                        if (EventWaitHandle.TryOpenExisting(ShowEventName, out showEvt))
                        {
                            using (showEvt) { showEvt.Set(); }
                        }
                    }
                    catch { }
                    return;
                }
                try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.High; }
                catch { }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                AppFonts.Load();
                using (EventWaitHandle showEvt = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName))
                {
                    Application.Run(new MainForm(showEvt));
                }
                GC.KeepAlive(mutex);
            }
        }
    }
}
