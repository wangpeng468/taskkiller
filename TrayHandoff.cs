using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace XTaskKiller
{
    internal enum TrayCommand
    {
        Show,
        Pick,
        Menu
    }

    internal sealed class TraySession
    {
        public string Search = string.Empty;
        public string LockedName = string.Empty;
        public uint Pid;
        public long ProcessCreated;
        public long Window;
        public string Status = string.Empty;
        public int Tone;
        public uint HotkeyModifiers, HotkeyKey;
        public string HotkeyDisplay = string.Empty;
        public bool MiddleClickClose;

        public void Write(BinaryWriter writer)
        {
            writer.Write(Search);
            writer.Write(LockedName);
            writer.Write(Pid);
            writer.Write(ProcessCreated);
            writer.Write(Window);
            writer.Write(Status);
            writer.Write(Tone);
            writer.Write(HotkeyModifiers);
            writer.Write(HotkeyKey);
            writer.Write(HotkeyDisplay);
            writer.Write(MiddleClickClose);
        }

        public static TraySession Read(BinaryReader reader)
        {
            return new TraySession
            {
                Search = reader.ReadString(),
                LockedName = reader.ReadString(),
                Pid = reader.ReadUInt32(),
                ProcessCreated = reader.ReadInt64(),
                Window = reader.ReadInt64(),
                Status = reader.ReadString(),
                Tone = reader.ReadInt32(),
                HotkeyModifiers = reader.ReadUInt32(),
                HotkeyKey = reader.ReadUInt32(),
                HotkeyDisplay = reader.ReadString(),
                MiddleClickClose = reader.ReadBoolean()
            };
        }

    }

    internal sealed class TrayHandoff : IDisposable
    {
        private const string Prefix = "--tray-handoff-";
        private const byte Ready = 1;
        internal const int HotkeyId = 0x5854;
        private readonly BinaryReader _input = new BinaryReader(Console.OpenStandardInput());
        private readonly Stream _output = Console.OpenStandardOutput();

        public TraySession ReceiveSession()
        {
            _output.WriteByte(Ready);
            _output.Flush();
            TraySession session = TraySession.Read(_input);
            return _input.BaseStream.ReadByte() == Ready ? session : null;
        }

        public static bool TryParse(string arg, out TrayCommand command)
        {
            command = TrayCommand.Show;
            return arg.StartsWith(Prefix, StringComparison.Ordinal)
                && Enum.TryParse(arg.Substring(Prefix.Length), true, out command)
                && Enum.IsDefined(typeof(TrayCommand), command);
        }

        internal sealed class Prepared : IDisposable
        {
            private readonly Process _process;
            public Prepared()
            {
                string executable = typeof(TrayHandoff).Assembly.Location;
                _process = Process.Start(new ProcessStartInfo
                {
                    FileName = Path.Combine(Path.GetDirectoryName(executable), "taskkiller-tray.exe"),
                    Arguments = "--handoff \"" + executable + "\"",
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true
                });
            }

            public bool WaitUntilReady()
            {
                byte[] reply = new byte[1];
                var read = _process.StandardOutput.BaseStream.ReadAsync(reply, 0, reply.Length);
                return read.Wait(4000) && read.Result == 1 && reply[0] == Ready;
            }

            public bool TransferOwnership(TraySession session, Action release, Action recover)
            {
                bool released = false;
                try
                {
                    Stream input = _process.StandardInput.BaseStream;
                    using (var writer = new BinaryWriter(input, Encoding.UTF8, true))
                    {
                        session.Write(writer);
                        writer.Flush();
                        released = true;
                        release();
                        writer.Write(Ready);
                    }
                    return true;
                }
                catch
                {
                    if (released) recover();
                    return false;
                }
            }

            public void Dispose()
            {
                _process.StandardInput.Dispose();
                _process.StandardOutput.Dispose();
                _process.Dispose();
            }
        }

        public static void Prepare(Action<Prepared> completed)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                Prepared successor = null;
                bool ready = false;
                try
                {
                    successor = new Prepared();
                    ready = successor.WaitUntilReady();
                }
                catch { }
                if (!ready && successor != null)
                {
                    successor.Dispose();
                    successor = null;
                }
                completed(successor);
            });
        }

        public void Dispose()
        {
            _input.Dispose();
            _output.Dispose();
        }
    }
}
