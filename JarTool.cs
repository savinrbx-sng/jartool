using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

[assembly: AssemblyTitle("JarTool")]
[assembly: AssemblyDescription("Декомпилятор и сборщик Java .jar, разбор .NET .exe")]
[assembly: AssemblyProduct("JarTool")]
[assembly: AssemblyCompany("HORIZONSMALL")]
[assembly: AssemblyVersion("1.6.0.0")]
[assembly: AssemblyFileVersion("1.6.0.0")]

namespace JarTool
{
    public class MainForm : Form
    {
        private TextBox txtJar, txtFilter;
        private Button btnPick, btnDecompile, btnScan, btnOpenOut, btnCopy, btnSave, btnBuild, btnContents, btnBuildExe;
        private RichTextBox log, codeBox;
        private ListBox fileList;
        private Label lblInfo, lblFile;
        private string jarPath = "";
        private string currentFile = "";
        private bool dirty = false;
        private List<string> javaFiles = new List<string>();
        private List<KeyValuePair<string, long>> archiveEntries = new List<KeyValuePair<string, long>>();
        private bool archiveMode = false;
        private string currentArchiveEntry = "";

        private static string cfrPath = "";

        // ---- достаём декомпилятор, вшитый внутрь exe ----
        public static string EnsureCfr()
        {
            if (cfrPath != "" && File.Exists(cfrPath)) return cfrPath;

            // 1) cfr.jar рядом с самой программой — как и просили
            try
            {
                string near = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "cfr.jar");
                if (File.Exists(near)) { cfrPath = near; return near; }
            }
            catch { }

            string dir = Path.Combine(Path.GetTempPath(), "JarTool_embedded");
            string target = Path.Combine(dir, "cfr.jar");

            try
            {
                var asm = Assembly.GetExecutingAssembly();
                string name = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("cfr.jar"));
                if (name != null)
                {
                    Directory.CreateDirectory(dir);
                    using (var s = asm.GetManifestResourceStream(name))
                    using (var f = File.Create(target))
                        s.CopyTo(f);
                    cfrPath = target;
                    return target;
                }
            }
            catch { }

            string external = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "cfr.jar");
            if (File.Exists(external)) { cfrPath = external; return external; }
            return "";
        }

        private static string FindJava()
        {
            // 1) JAVA_HOME — стандартное место установки JDK
            string home = Environment.GetEnvironmentVariable("JAVA_HOME");
            if (!string.IsNullOrEmpty(home))
            {
                string c = Path.Combine(home, "bin", "java.exe");
                if (File.Exists(c)) return c;
            }

            // 2) javaw/java из PATH
            string pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in pathVar.Split(';'))
            {
                if (dir.Trim() == "") continue;
                foreach (var имя in new[] { "java.exe", "javaw.exe" })
                {
                    string candidate = Path.Combine(dir.Trim(), имя);
                    if (File.Exists(candidate)) return candidate;
                }
            }

            // 3) установленные JDK в стандартных папках — берём самый свежий
            try
            {
                var корни = new List<string>();
                foreach (var база in new[]
                {
                    @"C:\Program Files\Java",
                    @"C:\Program Files\Eclipse Adoptium",
                    @"C:\Program Files\Microsoft",
                    @"C:\Program Files\Amazon Corretto"
                })
                    if (Directory.Exists(база)) корни.AddRange(Directory.GetDirectories(база));

                foreach (var к in корни.OrderByDescending(d => d))
                {
                    string c = Path.Combine(к, "bin", "java.exe");
                    if (File.Exists(c)) return c;
                }
            }
            catch { }

            return "";
        }

        /// <summary>javac рядом с найденной java (или в PATH).</summary>
        private static string FindJavac()
        {
            string java = FindJava();
            if (java != "")
            {
                string c = Path.Combine(Path.GetDirectoryName(java), "javac.exe");
                if (File.Exists(c)) return c;
            }
            string pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in pathVar.Split(';'))
            {
                if (dir.Trim() == "") continue;
                string c = Path.Combine(dir.Trim(), "javac.exe");
                if (File.Exists(c)) return c;
            }
            return "";
        }

        private static string FindJarTool()
        {
            string java = FindJava();
            if (java != "")
            {
                string c = Path.Combine(Path.GetDirectoryName(java), "jar.exe");
                if (File.Exists(c)) return c;
            }
            string pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in pathVar.Split(';'))
            {
                if (dir.Trim() == "") continue;
                string c = Path.Combine(dir.Trim(), "jar.exe");
                if (File.Exists(c)) return c;
            }
            return "";
        }

        /// <summary>Иконка окна: сначала вшитый ресурс, потом иконка самого exe.</summary>
        public static Icon LoadAppIcon()
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                string name = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("JarTool.ico"));
                if (name != null)
                {
                    using (var s = asm.GetManifestResourceStream(name))
                        if (s != null) return new Icon(s, 32, 32);
                }
            }
            catch { }

            try { return Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch { return null; }
        }

        public MainForm(string startJar = "")
        {
            var иконка = LoadAppIcon();
            if (иконка != null) Icon = иконка;
            ShowIcon = true;
            Text = "JarTool — декомпилятор, сборка .jar и проверка кода";
            Width = 1250;
            Height = 800;
            StartPosition = FormStartPosition.CenterScreen;
            AllowDrop = true;
            DragEnter += (s, e) =>
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                // принимаем ЛЮБОЙ файл: .jar, .hmod, .zip, .txt, .exe — что угодно
                if (files != null && files.Length == 1 && File.Exists(files[0]))
                    e.Effect = DragDropEffects.Copy;
            };
            DragDrop += (s, e) =>
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files == null || files.Length != 1) return;
                jarPath = files[0];
                txtJar.Text = jarPath;
                DescribeJar();
                Decompile();
            };
            BackColor = Color.FromArgb(24, 22, 30);
            ForeColor = Color.Gainsboro;
            Font = new Font("Segoe UI", 10f);

            var pnl = new Panel { Dock = DockStyle.Top, Height = 176, Padding = new Padding(10) };
            pnl.BackColor = Color.FromArgb(34, 30, 44);

            pnl.Controls.Add(new Label
            {
                Text = "Файл (.jar / .exe / .dll):",
                ForeColor = Color.Gainsboro,
                Location = new Point(12, 10),
                AutoSize = true
            });

            txtJar = new TextBox
            {
                Location = new Point(12, 34),
                Width = 760,
                ReadOnly = true,
                BackColor = Color.FromArgb(45, 40, 58),
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle
            };
            pnl.Controls.Add(txtJar);

            btnPick = MakeButton("Выбрать…", 782, 32, 110);
            btnPick.Click += (s, e) => PickJar();
            pnl.Controls.Add(btnPick);

            lblInfo = new Label
            {
                Location = new Point(12, 62),
                AutoSize = true,
                ForeColor = Color.MediumPurple,
                Text = "файл не выбран"
            };
            pnl.Controls.Add(lblInfo);

            btnDecompile = MakeButton("Декомпилировать и показать код", 12, 92, 260);
            btnDecompile.Click += (s, e) => Decompile();
            pnl.Controls.Add(btnDecompile);

            btnScan = MakeButton("Проверить на вирусы", 282, 92, 170);
            btnScan.Click += (s, e) => ScanAndShow();
            pnl.Controls.Add(btnScan);

            btnOpenOut = MakeButton("Открыть папку", 462, 92, 130);
            btnOpenOut.Click += (s, e) => OpenOutput();
            pnl.Controls.Add(btnOpenOut);

            btnCopy = MakeButton("Скопировать код", 602, 92, 150);
            btnCopy.Click += (s, e) => CopyCode();
            pnl.Controls.Add(btnCopy);

            btnSave = MakeButton("Сохранить (Ctrl+S)", 762, 92, 170);
            btnSave.Click += (s, e) => SaveCode();
            pnl.Controls.Add(btnSave);

            btnBuild = MakeButton("Собрать .jar", 12, 126, 200);
            btnBuild.Click += (s, e) => BuildJar();
            pnl.Controls.Add(btnBuild);

            btnBuildExe = MakeButton("Собрать .exe", 222, 126, 200);
            btnBuildExe.Click += (s, e) => BuildExe();
            pnl.Controls.Add(btnBuildExe);

            btnContents = MakeButton("Содержимое", 432, 126, 170);
            btnContents.Click += (s, e) => ShowArchiveContents();
            pnl.Controls.Add(btnContents);

            Controls.Add(pnl);

            var splitMain = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Vertical,
                SplitterWidth = 6,
                BackColor = Color.FromArgb(60, 50, 80)
            };
            Controls.Add(splitMain);
            splitMain.BringToFront();

            var splitLeft = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Horizontal,
                SplitterWidth = 6,
                BackColor = Color.FromArgb(60, 50, 80)
            };
            splitMain.Panel1.Controls.Add(splitLeft);

            log = new RichTextBox
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(16, 14, 20),
                ForeColor = Color.Gainsboro,
                Font = new Font("Consolas", 9.5f),
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                WordWrap = true
            };
            splitLeft.Panel1.Controls.Add(log);

            var listPanel = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(20, 18, 26) };
            splitLeft.Panel2.Controls.Add(listPanel);

            var filterPanel = new Panel { Dock = DockStyle.Top, Height = 34, BackColor = Color.FromArgb(28, 24, 38) };
            listPanel.Controls.Add(filterPanel);

            filterPanel.Controls.Add(new Label
            {
                Text = "поиск:",
                ForeColor = Color.Gray,
                Location = new Point(8, 8),
                AutoSize = true
            });

            txtFilter = new TextBox
            {
                Location = new Point(60, 5),
                Width = 260,
                BackColor = Color.FromArgb(45, 40, 58),
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle
            };
            txtFilter.TextChanged += (s, e) => FillList();
            filterPanel.Controls.Add(txtFilter);

            fileList = new ListBox
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(16, 14, 20),
                ForeColor = Color.Gainsboro,
                BorderStyle = BorderStyle.None,
                Font = new Font("Consolas", 9.5f),
                IntegralHeight = false
            };
            fileList.SelectedIndexChanged += (s, e) => ShowSelectedCode();
            listPanel.Controls.Add(fileList);
            fileList.BringToFront();

            var codePanel = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(16, 14, 20) };
            splitMain.Panel2.Controls.Add(codePanel);

            lblFile = new Label
            {
                Dock = DockStyle.Top,
                Height = 26,
                Text = "  код появится здесь после декомпиляции",
                ForeColor = Color.MediumPurple,
                BackColor = Color.FromArgb(28, 24, 38),
                TextAlign = ContentAlignment.MiddleLeft
            };
            codePanel.Controls.Add(lblFile);

            codeBox = new RichTextBox
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(16, 14, 20),
                ForeColor = Color.Gainsboro,
                Font = new Font("Consolas", 10f),
                ReadOnly = false,
                BorderStyle = BorderStyle.None,
                WordWrap = false,
                AcceptsTab = true,
                HideSelection = false
            };
            codeBox.TextChanged += (s, e) =>
            {
                if (suppressDirty) return;
                if (currentFile == "" && currentArchiveEntry == "") return;
                dirty = true;
                if (!lblFile.Text.EndsWith(" *")) lblFile.Text += " *";
            };
            codeBox.KeyDown += (s, e) =>
            {
                if (e.Control && e.KeyCode == Keys.S)
                {
                    e.SuppressKeyPress = true;
                    SaveCode();
                }
            };
            codePanel.Controls.Add(codeBox);
            codeBox.BringToFront();

            Say("Декомпилятор вшит внутрь этой программы — отдельный cfr.jar не нужен.", Color.Gray);
            Say("1) Выбери .jar   2) «Декомпилировать и показать код»   3) кликай классы слева.", Color.DimGray);
            Say("Правь код прямо здесь (Ctrl+S) и жми «Собрать .jar» — соберёт обратно в рабочий архив.", Color.DimGray);
        }

        private Button MakeButton(string text, int x, int y, int w)
        {
            var b = new Button
            {
                Text = text,
                Location = new Point(x, y),
                Width = w,
                Height = 30,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(88, 60, 140),
                ForeColor = Color.White
            };
            b.FlatAppearance.BorderColor = Color.MediumPurple;
            return b;
        }

        private void Say(string text, Color? color = null)
        {
            log.SelectionStart = log.TextLength;
            log.SelectionColor = color ?? Color.Gainsboro;
            log.AppendText(text + Environment.NewLine);
            log.SelectionStart = log.TextLength;
            log.ScrollToCaret();
        }

        private string OutDir()
        {
            string baseName = Path.GetFileNameWithoutExtension(jarPath);
            return Path.Combine(Path.GetDirectoryName(Application.ExecutablePath),
                                "декомпилированное", baseName);
        }

        private void PickJar()
        {
            using (var d = new OpenFileDialog())
            {
                d.Filter = "Всё, что можно открыть (*.jar;*.hmod;*.zip;*.exe;*.dll;*.txt)|*.jar;*.hmod;*.zip;*.exe;*.dll;*.txt" +
                           "|Java-архивы (*.jar;*.hmod;*.zip)|*.jar;*.hmod;*.zip" +
                           "|Текст и конфиги (*.txt;*.yml;*.json;*.properties;*.md)|*.txt;*.yml;*.yaml;*.json;*.properties;*.md;*.cfg;*.toml" +
                           "|.NET-файлы (*.exe;*.dll)|*.exe;*.dll" +
                           "|Все файлы (*.*)|*.*";
                d.Title = "Выбери файл для разбора — подойдёт любой";
                if (d.ShowDialog() != DialogResult.OK) return;
                jarPath = d.FileName;
                txtJar.Text = jarPath;
                archiveMode = false;
                DescribeJar();
            }
        }

        private static int CountClassesInBytes(byte[] bytes, out int assets)
        {
            assets = 0;
            try
            {
                using (var ms = new MemoryStream(bytes))
                using (var z = new ZipArchive(ms, ZipArchiveMode.Read))
                {
                    int c = 0;
                    foreach (var e in z.Entries)
                    {
                        string n = e.FullName.ToLowerInvariant();
                        if (n.EndsWith(".class")) c++;
                        else if (n.StartsWith("assets/")) assets++;
                    }
                    return c;
                }
            }
            catch { return 0; }
        }

        /// <summary>Это zip-архив (jar/hmod/zip)? Определяем по «магии» PK, а не по расширению.</summary>
        public static bool IsZipFile(string path)
        {
            try
            {
                using (var f = File.OpenRead(path))
                {
                    int a = f.ReadByte(), b = f.ReadByte(), c = f.ReadByte(), d = f.ReadByte();
                    return a == 0x50 && b == 0x4B && (c == 0x03 || c == 0x05 || c == 0x07);
                }
            }
            catch { return false; }
        }

        /// <summary>Похоже на текст: нет нулевых байтов и валидный UTF-8.</summary>
        public static bool LooksLikeText(byte[] data)
        {
            int провер = Math.Min(data.Length, 8192);
            for (int i = 0; i < провер; i++)
                if (data[i] == 0) return false;
            try
            {
                new UTF8Encoding(false, true).GetString(data, 0, провер);
                return true;
            }
            catch
            {
                // не UTF-8 — попробуем cp1251, русские .txt часто в ней
                try
                {
                    Encoding.GetEncoding(1251).GetString(data, 0, провер);
                    return true;
                }
                catch { return false; }
            }
        }

        private void DescribeJar()
        {
            // обычный текстовый файл — показываем прямо в окне кода
            if (!IsZipFile(jarPath))
            {
                if (IsManaged(jarPath)) { DescribeBinary(); return; }

                byte[] всё;
                try { всё = File.ReadAllBytes(jarPath); }
                catch (Exception ex) { Say("Не смог прочитать: " + ex.Message, Color.OrangeRed); return; }

                if (LooksLikeText(всё))
                {
                    lblInfo.Text = string.Format("текстовый файл  •  {0:0.0} КБ  •  {1} строк",
                        всё.Length / 1024.0, CountLines(всё));
                    Say("");
                    Say("Файл: " + jarPath, Color.MediumPurple);
                    Say("Текст открыт справа — можно править и сохранить (Ctrl+S).", Color.LightGreen);

                    string t = DecodeText(всё);
                    bool tooBig = t.Length > 150000;
                    if (t.Length > 600000) t = t.Substring(0, 600000) + "\n\n... файл слишком большой, показано начало";
                    suppressDirty = true;
                    codeBox.Text = t;
                    suppressDirty = false;
                    currentFile = jarPath;
                    currentArchiveEntry = "";
                    dirty = false;
                    lblFile.Text = "  " + Path.GetFileName(jarPath) + "   (" + t.Length + " символов)";
                    return;
                }

                DescribeBinary();
                return;
            }

            try
            {
                var fi = new FileInfo(jarPath);
                int classes = 0, assets = 0, nested = 0, всего = 0;
                string kind = Path.GetExtension(jarPath).ToLowerInvariant() == ".hmod"
                    ? "hMod-мод (старый формат)" : "обычный jar";

                using (var zip = ZipFile.OpenRead(jarPath))
                {
                    foreach (var e in zip.Entries)
                    {
                        string n = e.FullName.ToLowerInvariant();
                        if (n.EndsWith("/")) continue;
                        всего++;

                        if (n.EndsWith(".jar"))
                        {
                            nested++;
                            if (e.Length < 40 * 1024 * 1024)
                            {
                                byte[] buf;
                                using (var s = e.Open())
                                using (var ms = new MemoryStream()) { s.CopyTo(ms); buf = ms.ToArray(); }
                                int a;
                                classes += CountClassesInBytes(buf, out a);
                                assets += a;
                            }
                            continue;
                        }

                        if (n.EndsWith(".class")) classes++;
                        else if (n.StartsWith("assets/")) assets++;
                        if (n == "fabric.mod.json") kind = "Fabric-мод";
                        else if (n == "meta-inf/mods.toml" && kind == "обычный jar") kind = "Forge-мод";
                        else if ((n == "plugin.yml" || n == "paper-plugin.yml") && kind == "обычный jar") kind = "Bukkit/Paper плагин";
                        else if (n == "mcmod.info" && kind == "обычный jar") kind = "hMod/Forge-мод";
                    }
                }

                lblInfo.Text = string.Format("{0}  •  {1:0.0} МБ  •  файлов: {2}  •  классов: {3}  •  ассетов: {4}{5}",
                    kind, fi.Length / 1048576.0, всего, classes, assets,
                    nested > 0 ? "  •  вложенных jar: " + nested : "");

                Say("");
                Say("Файл: " + jarPath, Color.MediumPurple);
                Say("Тип: " + kind + " | файлов: " + всего + " | классов: " + classes + " | ассетов: " + assets, Color.Gray);
                if (nested > 0)
                    Say("Это jar-обёртка: внутри ещё " + nested + " архив(ов), их тоже разберу.", Color.Orange);
                Say("Кнопка «Содержимое» покажет все файлы внутри — включая .txt и .yml.", Color.DimGray);
            }
            catch (Exception ex)
            {
                Say("Не смог прочитать архив: " + ex.Message, Color.OrangeRed);
            }
        }

        private static int CountLines(byte[] data)
        {
            int n = 0;
            foreach (var b in data) if (b == (byte)'\n') n++;
            return n + 1;
        }

        /// <summary>UTF-8, а если не вышло — cp1251 (русские тексты часто в ней).</summary>
        private static string DecodeText(byte[] data)
        {
            try { return new UTF8Encoding(false, true).GetString(data); }
            catch { try { return Encoding.GetEncoding(1251).GetString(data); } catch { return Encoding.Default.GetString(data); } }
        }

        private List<string> ExtractNestedJars() { return ExtractNestedJarsFrom(jarPath); }

        internal static List<string> ExtractNestedJarsFrom(string sourceJar)
        {
            var list = new List<string>();
            string dir = Path.Combine(Path.GetTempPath(), "JarTool_nested",
                                      Path.GetFileNameWithoutExtension(sourceJar));
            try { Directory.CreateDirectory(dir); } catch { return list; }

            using (var zip = ZipFile.OpenRead(sourceJar))
            {
                foreach (var e in zip.Entries)
                {
                    if (!e.FullName.ToLowerInvariant().EndsWith(".jar")) continue;
                    if (e.Length == 0 || e.Length > 40 * 1024 * 1024) continue;
                    string safe = e.FullName.Replace('/', '_');
                    string target = Path.Combine(dir, safe);
                    try
                    {
                        using (var s = e.Open())
                        using (var f = File.Create(target)) s.CopyTo(f);
                        list.Add(target);
                    }
                    catch { }
                }
            }
            return list;
        }

        private static bool IsManaged(string path)
        {
            try { AssemblyName.GetAssemblyName(path); return true; }
            catch { return false; }
        }

        private void DescribeBinary()
        {
            var fi = new FileInfo(jarPath);
            bool managed = IsManaged(jarPath);
            lblInfo.Text = string.Format("{0}  •  {1:0.0} МБ  •  {2}",
                managed ? ".NET-сборка" : "нативный exe/dll",
                fi.Length / 1048576.0,
                managed ? "можно получить C#-код" : "исходника нет — вытащу строки");

            Say("");
            Say("Файл: " + jarPath, Color.MediumPurple);
            if (managed)
                Say(".NET-сборка: декомпилирую в C# (нужен ilspycmd).", Color.Gray);
            else
                Say("Нативный файл: исходный код в него не вшит. Вытащу строки и имена — по ним видно, что программа делает.", Color.Orange);

            string имя = Path.GetFileNameWithoutExtension(jarPath).ToLowerInvariant();
            string ext = Path.GetExtension(jarPath).ToLowerInvariant();

            if (имя == "java" || имя == "javaw" || имя == "javaws")
            {
                Say("Это лаунчер Java, а не программа: сам код лежит в jvm.dll и в .jar-файлах.", Color.Gray);
                Say("  Например: java -jar cfr.jar <файл.jar> — так и работает декомпиляция.", Color.DimGray);
            }

            // объясняем прямо в окне, почему исходников нет и что делать
            var подсказка = new StringBuilder();
            подсказка.AppendLine("ИСХОДНОГО КОДА В ЭТОМ ФАЙЛЕ НЕТ");
            подсказка.AppendLine();
            подсказка.AppendLine("Файл: " + Path.GetFileName(jarPath));
            подсказка.AppendLine("Размер: " + (fi.Length / 1048576.0).ToString("0.0") + " МБ");
            подсказка.AppendLine();

            if (ext == ".dll" || ext == ".so" || ext == ".dylib")
            {
                подсказка.AppendLine("Это нативная библиотека (машинный код), а не программа на Java или C#.");
                подсказка.AppendLine("Внутри — готовые инструкции процессора, а не текст, который можно прочитать.");
                подсказка.AppendLine("Исходники в такие файлы не попадают: компилятор их выбрасывает.");
            }
            else
            {
                подсказка.AppendLine("Это нативный exe: внутри машинный код, а не исходник.");
            }

            подсказка.AppendLine();
            подсказка.AppendLine("Что можно сделать:");
            подсказка.AppendLine("  • посмотреть строки — они уже вытащены в strings.txt слева;");
            подсказка.AppendLine("  • открыть .jar и посмотреть настоящий код — вот там .java читаются;");
            подсказка.AppendLine("  • дизассемблировать (IDA, Ghidra) — это уже уровень «читать ассемблер».");
            подсказка.AppendLine();
            подсказка.AppendLine("Справка: JarTool показывает код из .jar (Java) и из .NET-сборок (.exe/.dll на C#).");
            подсказка.AppendLine("Нативные .dll вроде jvm.dll к ним не относятся.");

            lblFile.Text = "  исходного кода нет — это машинный код, см. объяснение справа";
            suppressDirty = true;
            codeBox.Text = подсказка.ToString();
            suppressDirty = false;
            currentFile = "";
            currentArchiveEntry = "";
        }

        private static string FindIlspy()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[] candidates = new[]
            {
                Path.Combine(home, ".dotnet", "tools", "ilspycmd.exe"),
                Path.Combine(home, ".dotnet", "tools", "ilspycmd"),
                @"C:\Program Files\dotnet\tools\ilspycmd.exe"
            };
            foreach (var c in candidates) if (File.Exists(c)) return c;

            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in path.Split(';'))
            {
                if (dir.Trim() == "") continue;
                string c = Path.Combine(dir.Trim(), "ilspycmd.exe");
                if (File.Exists(c)) return c;
            }
            return "";
        }

        private static string FindDotnet()
        {
            string[] candidates = new[]
            {
                @"C:\Program Files\dotnet\dotnet.exe",
                @"C:\Program Files (x86)\dotnet\dotnet.exe"
            };
            foreach (var c in candidates) if (File.Exists(c)) return c;
            return "dotnet";
        }

        private static ProcessStartInfo BuildIlspy(string input, string outDir)
        {
            // 1) ilspycmd, положенный рядом с программой в папку ilspy
            string localDll = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "ilspy", "ilspycmd.dll");
            if (File.Exists(localDll))
                return new ProcessStartInfo(FindDotnet())
                {
                    Arguments = "\"" + localDll + "\" -o \"" + outDir + "\" \"" + input + "\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

            // 2) глобально установленный ilspycmd
            string exe = FindIlspy();
            if (exe != "")
                return new ProcessStartInfo(exe)
                {
                    Arguments = "-o \"" + outDir + "\" \"" + input + "\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

            return null;
        }

        private void DecompileDotNet()
        {
            string outDir = OutDir();
            Directory.CreateDirectory(outDir);

            string ilspy = FindIlspy();
            bool managed = IsManaged(jarPath);
            var ilspyPsi = managed ? BuildIlspy(jarPath, outDir) : null;
            if (!managed)
                Say("Это нативный exe: C#-кода в нём нет, только строки.", Color.Orange);

            if (ilspyPsi != null)
            {
                Say("Декомпилирую .NET в: " + outDir, Color.MediumPurple);
                try
                {
                    using (var p = Process.Start(ilspyPsi))
                    {
                        p.OutputDataReceived += (s, e) => { if (e.Data != null) BeginInvoke(new Action(() => Say(e.Data, Color.DimGray))); };
                        p.ErrorDataReceived += (s, e) => { if (e.Data != null) BeginInvoke(new Action(() => Say(e.Data, Color.Orange))); };
                        p.BeginOutputReadLine();
                        p.BeginErrorReadLine();
                        p.WaitForExit();
                    }
                }
                catch (Exception ex)
                {
                    Say("ilspycmd не запустился: " + ex.Message, Color.OrangeRed);
                }
            }
            else
            {
                Say("ilspycmd не найден — вытаскиваю строки вместо кода.", Color.Orange);
            }

            int strings = DumpStrings(outDir);
            Say("Строк вытащено: " + strings + "  → strings.txt", Color.LightGreen);

            javaFiles = Directory.GetFiles(outDir, "*.cs", SearchOption.AllDirectories)
                                 .OrderBy(f => f).ToList();

            // строки показываем сразу — иначе окно остаётся пустым и непонятно, что нашли
            string файлСтрок = Path.Combine(outDir, "strings.txt");
            if (File.Exists(файлСтрок) && !javaFiles.Contains(файлСтрок))
                javaFiles.Insert(0, файлСтрок);

            FillList();
            Say("Готово: файлов .cs — " + (javaFiles.Count - (File.Exists(файлСтрок) ? 1 : 0)) + ".", Color.LightGreen);

            if (File.Exists(файлСтрок))
            {
                string т;
                try { т = File.ReadAllText(файлСтрок, Encoding.UTF8); }
                catch { т = ""; }
                if (т.Length > 400000) т = т.Substring(0, 400000) + "\n\n... показано начало";
                suppressDirty = true;
                codeBox.Text = т;
                suppressDirty = false;
                currentFile = файлСтрок;
                currentArchiveEntry = "";
                dirty = false;
                shownIndex = 0;
                lblFile.Text = "  strings.txt   (" + т.Length + " символов) — это строки из файла, не исходник";
                if (fileList.Items.Count > 0) { ignoreSelection = true; fileList.SelectedIndex = 0; ignoreSelection = false; }
            }
            else
            {
                currentFile = "";
                dirty = false;
                shownIndex = -1;
                suppressDirty = true;
                codeBox.Text = "";
                suppressDirty = false;
                lblFile.Text = "  выбери файл слева — код появится здесь";
            }
        }

        private int DumpStrings(string outDir) { return DumpStringsFrom(jarPath, outDir); }

        internal static int DumpStringsFrom(string input, string outDir)
        {
            var text = new StringBuilder();
            byte[] data = File.ReadAllBytes(input);

            var ascii = new StringBuilder();
            var wide = new StringBuilder();
            int count = 0;

            for (int i = 0; i + 1 < data.Length; i++)
            {
                byte b = data[i];
                if (b >= 32 && b < 127) ascii.Append((char)b);
                else
                {
                    if (Accept(ascii.ToString())) { text.AppendLine(ascii.ToString()); count++; }
                    ascii.Clear();
                }

                char w = (char)(data[i] | (data[i + 1] << 8));
                if (data[i + 1] == 0 && data[i] >= 32 && data[i] < 127) wide.Append(w);
                else
                {
                    if (Accept(wide.ToString())) { text.AppendLine("[utf16] " + wide); count++; }
                    wide.Clear();
                }
            }
            if (Accept(ascii.ToString())) { text.AppendLine(ascii.ToString()); count++; }
            if (Accept(wide.ToString())) { text.AppendLine("[utf16] " + wide); count++; }

            try
            {
                File.WriteAllText(Path.Combine(outDir, "strings.txt"), text.ToString(), new UTF8Encoding(false));
            }
            catch { }
            return count;
        }

        // отсеиваем куски машинного кода: только буквы/цифры/обычные разделители
        private static bool Accept(string s)
        {
            if (s.Length < 6) return false;
            int letters = 0;
            foreach (char c in s)
            {
                bool ok = char.IsLetterOrDigit(c) || c == ' ' || c == '_' || c == '.' ||
                          c == '-' || c == '/' || c == ':' || c == '\\' || c == '@' ||
                          c == '$' || c == '+' || c == '%' || c == ',' || c == '!';
                if (!ok) return false;
                if (char.IsLetter(c)) letters++;
            }
            return letters >= 4;
        }

        private void Decompile()
        {
            if (jarPath == "") { Say("Сначала выбери файл", Color.OrangeRed); return; }

            if (!IsZipFile(jarPath))
            {
                DecompileDotNet();
                return;
            }

            archiveMode = false;

            string cfr = EnsureCfr();
            if (cfr == "") { Say("Декомпилятор не найден внутри программы.", Color.OrangeRed); return; }

            string java = FindJava();
            if (java == "") { Say("Java не найдена. Установи Java 17+ и повтори.", Color.OrangeRed); return; }

            string outDir = OutDir();
            Say("");
            Say("Декомпилирую в: " + outDir, Color.MediumPurple);

            Cursor = Cursors.WaitCursor;
            btnDecompile.Enabled = false;
            try
            {
                RunCfr(java, cfr, jarPath, outDir);

                var nestedJars = ExtractNestedJars();
                if (nestedJars.Count > 0)
                {
                    Say("Вложенных архивов: " + nestedJars.Count + " — разбираю каждый отдельно.", Color.Orange);
                    foreach (var nj in nestedJars)
                    {
                        string baseName = Path.GetFileNameWithoutExtension(nj);
                        if (baseName.EndsWith(".jar")) baseName = Path.GetFileNameWithoutExtension(baseName);
                        string sub = Path.Combine(outDir, baseName);
                        Say("  → " + Path.GetFileName(nj), Color.DimGray);
                        RunCfr(java, cfr, nj, sub);
                    }
                }

                javaFiles = Directory.Exists(outDir)
                    ? Directory.GetFiles(outDir, "*.java", SearchOption.AllDirectories).OrderBy(f => f).ToList()
                    : new List<string>();

                FillList();
                Say("Готово: файлов .java — " + javaFiles.Count + ". Кликай классы слева.", Color.LightGreen);

                // пустая вкладка: ничего не открываем сами
                currentFile = "";
                dirty = false;
                shownIndex = -1;
                suppressDirty = true;
                codeBox.Text = "";
                suppressDirty = false;
                lblFile.Text = "  выбери класс слева — код появится здесь";
            }
            catch (Exception ex)
            {
                Say("Ошибка: " + ex.Message, Color.OrangeRed);
            }
            finally
            {
                Cursor = Cursors.Default;
                btnDecompile.Enabled = true;
            }
        }

        private static string Relativize(string baseDir, string full)
        {
            string b = baseDir.TrimEnd('\\') + "\\";
            if (full.StartsWith(b, StringComparison.OrdinalIgnoreCase))
                return full.Substring(b.Length).Replace('\\', '/');
            return full.Replace('\\', '/');
        }

        private void RunCfr(string java, string cfr, string input, string outDir)
        {
            var psi = new ProcessStartInfo(java)
            {
                Arguments = "-jar \"" + cfr + "\" \"" + input + "\" --outputdir \"" + outDir + "\" --silent true",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using (var p = Process.Start(psi))
            {
                p.OutputDataReceived += (s, e) => { if (e.Data != null) BeginInvoke(new Action(() => Say(e.Data, Color.DimGray))); };
                p.ErrorDataReceived += (s, e) =>
                {
                    if (e.Data != null && !e.Data.Contains("Exception"))
                        BeginInvoke(new Action(() => Say(e.Data, Color.Orange)));
                };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                p.WaitForExit();
            }
        }

        private void FillList()
        {
            string filter = txtFilter.Text.Trim().ToLowerInvariant();
            ignoreSelection = true;
            int keep = fileList.SelectedIndex;
            fileList.BeginUpdate();
            fileList.Items.Clear();

            if (archiveMode)
            {
                foreach (var e in archiveEntries)
                {
                    if (filter != "" && e.Key.ToLowerInvariant().IndexOf(filter) < 0) continue;
                    fileList.Items.Add(e.Key);
                }
                fileList.EndUpdate();
                if (keep >= 0 && keep < fileList.Items.Count) fileList.SelectedIndex = keep;
                ignoreSelection = false;
                lblFile.Text = "  файлов внутри: " + fileList.Items.Count + " — кликни любой, покажу содержимое";
                return;
            }

            foreach (var f in javaFiles)
            {
                string rel = Relativize(OutDir(), f);
                if (filter != "" && rel.ToLowerInvariant().IndexOf(filter) < 0) continue;
                fileList.Items.Add(rel);
            }
            fileList.EndUpdate();
            if (keep >= 0 && keep < fileList.Items.Count) fileList.SelectedIndex = keep;
            ignoreSelection = false;
            lblFile.Text = "  классов в списке: " + fileList.Items.Count;
        }

        /// <summary>Для нативного файла: вытащить строки и показать их прямо в окне.</summary>
        private void ПоказатьСтрокиБинарника()
        {
            if (jarPath == "") { Say("Сначала выбери файл", Color.OrangeRed); return; }

            string outDir = OutDir();
            Directory.CreateDirectory(outDir);
            int сколько = DumpStrings(outDir);
            string файл = Path.Combine(outDir, "strings.txt");

            if (!File.Exists(файл) || сколько == 0)
            {
                supplyEmpty("в этом файле не нашлось читаемых строк — скорее всего он сжат или зашифрован");
                return;
            }

            string т;
            try { т = File.ReadAllText(файл, Encoding.UTF8); }
            catch (Exception ex) { supplyEmpty("не смог прочитать строки: " + ex.Message); return; }

            if (т.Length > 400000) т = т.Substring(0, 400000) + "\n\n... показано начало";

            suppressDirty = true;
            codeBox.Text = т;
            suppressDirty = false;
            currentFile = файл;
            currentArchiveEntry = "";
            dirty = false;
            lblFile.Text = "  strings.txt   (" + сколько + " строк) — это строки из файла, не исходник";
            Say("Строк в файле: " + сколько + " — показал их справа, файл: " + файл, Color.LightGreen);
        }

        /// <summary>Показывает ВСЕ файлы внутри архива: .class, .txt, .yml, картинки — что есть.</summary>
        private void ShowArchiveContents()
        {
            if (jarPath == "") { Say("Сначала выбери файл", Color.OrangeRed); return; }

            if (!IsZipFile(jarPath))
            {
                if (codeBox.Text.Trim().Length > 0)
                {
                    Say("Это не архив — один файл, он открыт справа.", Color.Orange);
                    return;
                }
                // окно пустое: значит это бинарник — покажем строки
                ПоказатьСтрокиБинарника();
                return;
            }

            archiveEntries.Clear();
            try
            {
                using (var zip = ZipFile.OpenRead(jarPath))
                {
                    foreach (var e in zip.Entries)
                    {
                        if (e.FullName.EndsWith("/")) continue;
                        archiveEntries.Add(new KeyValuePair<string, long>(e.FullName, e.Length));
                    }
                }
            }
            catch (Exception ex)
            {
                Say("Не смог открыть архив: " + ex.Message, Color.OrangeRed);
                return;
            }

            archiveEntries = archiveEntries.OrderBy(kv => kv.Key).ToList();
            archiveMode = true;
            currentFile = "";
            FillList();

            int текстов = archiveEntries.Count(kv =>
                new[] { ".txt", ".yml", ".yaml", ".json", ".properties", ".md", ".cfg", ".toml", ".xml", ".html", ".csv", ".log" }
                .Contains(Path.GetExtension(kv.Key).ToLowerInvariant()));

            Say("");
            Say("Содержимое «" + Path.GetFileName(jarPath) + "»: " + archiveEntries.Count + " файлов", Color.MediumPurple);
            Say("  из них текстовых: " + текстов + " — их можно читать и править прямо здесь", Color.Gray);
            Say("  фильтр сверху слева помогает найти нужный файл", Color.DimGray);
        }

        private void ShowArchiveEntry(string rel)
        {
            currentArchiveEntry = "";
            byte[] data;
            try
            {
                using (var zip = ZipFile.OpenRead(jarPath))
                {
                    var entry = zip.GetEntry(rel);
                    if (entry == null) { Say("файл не найден внутри архива: " + rel, Color.Orange); return; }
                    if (entry.Length > 20 * 1024 * 1024)
                    {
                        supplyEmpty("файл слишком большой: " + (entry.Length / 1048576.0).ToString("0.0") + " МБ");
                        return;
                    }
                    using (var s = entry.Open())
                    using (var ms = new MemoryStream()) { s.CopyTo(ms); data = ms.ToArray(); }
                }
            }
            catch (Exception ex)
            {
                supplyEmpty("не смог прочитать: " + ex.Message);
                return;
            }

            string ext = Path.GetExtension(rel).ToLowerInvariant();

            if (ext == ".class")
            {
                supplyEmpty("это байткод .class — нажми «Декомпилировать и показать код», чтобы получить исходник");
                return;
            }
            if (ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".gif" || ext == ".bmp")
            {
                supplyEmpty("картинка " + (data.Length / 1024.0).ToString("0.0") + " КБ — открой в проводнике, чтобы посмотреть");
                return;
            }
            if (ext == ".ogg" || ext == ".wav" || ext == ".mp3")
            {
                supplyEmpty("звук " + (data.Length / 1024.0).ToString("0.0") + " КБ — открой в проводнике, чтобы послушать");
                return;
            }

            string текст;
            if (LooksLikeText(data))
            {
                текст = DecodeText(data);
            }
            else
            {
                // бинарный — покажем hex-дамп начала, чтобы было видно, что внутри
                var sb = new StringBuilder();
                sb.AppendLine("двоичный файл, " + data.Length + " байт. Начало в hex:");
                sb.AppendLine();
                int предел = Math.Min(data.Length, 512);
                for (int i = 0; i < предел; i += 16)
                {
                    sb.Append(i.ToString("X6")).Append("  ");
                    for (int j = 0; j < 16 && i + j < предел; j++)
                        sb.Append(data[i + j].ToString("X2")).Append(' ');
                    sb.AppendLine();
                }
                текст = sb.ToString();
            }

            if (текст.Length > 600000)
                текст = текст.Substring(0, 600000) + "\n\n... файл слишком большой, показано начало";

            suppressDirty = true;
            codeBox.Text = текст;
            if (текст.Length < 150000) HighlightJava(текст);
            suppressDirty = false;

            currentFile = "";
            dirty = false;
            currentArchiveEntry = rel;
            lblFile.Text = "  " + rel + "   (" + (data.Length / 1024.0).ToString("0.0") + " КБ) — можно править, Ctrl+S запишет в архив";
        }

        private void supplyEmpty(string msg)
        {
            suppressDirty = true;
            codeBox.Text = msg;
            suppressDirty = false;
            currentFile = "";
            currentArchiveEntry = "";
            dirty = false;
        }

        /// <summary>Заменяет файл внутри zip: пересобирает архив во временный и подменяет.</summary>
        private static void ReplaceZipEntry(string archivePath, string entryName, string newText)
        {
            byte[] новое = new UTF8Encoding(false).GetBytes(newText);
            string temp = archivePath + ".tmp";
            if (File.Exists(temp)) File.Delete(temp);

            using (var src = ZipFile.OpenRead(archivePath))
            using (var dstStream = new FileStream(temp, FileMode.Create, FileAccess.Write))
            using (var dst = new ZipArchive(dstStream, ZipArchiveMode.Create))
            {
                bool заменено = false;
                foreach (var e in src.Entries)
                {
                    if (e.FullName == entryName)
                    {
                        var ne = dst.CreateEntry(entryName, CompressionLevel.Optimal);
                        using (var o = ne.Open()) o.Write(новое, 0, новое.Length);
                        заменено = true;
                    }
                    else
                    {
                        var ne = dst.CreateEntry(e.FullName, CompressionLevel.Optimal);
                        using (var i = e.Open())
                        using (var o = ne.Open()) i.CopyTo(o);
                    }
                }
                if (!заменено)
                {
                    var ne = dst.CreateEntry(entryName, CompressionLevel.Optimal);
                    using (var o = ne.Open()) o.Write(новое, 0, новое.Length);
                }
            }

            File.Copy(temp, archivePath, true);
            File.Delete(temp);
        }

        private int shownIndex = -1;

        private void ShowSelectedCode()
        {
            if (ignoreSelection || fileList.SelectedIndex < 0) return;

            int index = fileList.SelectedIndex;
            string rel = fileList.SelectedItem.ToString();

            // режим «содержимое архива» — читаем прямо из zip, без распаковки
            if (archiveMode)
            {
                ShowArchiveEntry(rel);
                shownIndex = index;
                return;
            }

            string full = Path.Combine(OutDir(), rel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(full)) return;

            // этот же файл уже открыт — ничего не делаем
            if (string.Equals(full, currentFile, StringComparison.OrdinalIgnoreCase))
            {
                shownIndex = index;
                return;
            }

            if (dirty && currentFile != "")
            {
                var answer = MessageBox.Show("В текущем файле есть несохранённые правки. Сохранить?",
                    "JarTool", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);

                if (answer == DialogResult.Cancel)
                {
                    // возвращаем подсветку на тот класс, код которого сейчас в окне
                    ignoreSelection = true;
                    fileList.SelectedIndex = shownIndex;
                    ignoreSelection = false;
                    return;
                }
                if (answer == DialogResult.Yes) SaveCode();
                else dirty = false;
            }

            string text;
            try { text = File.ReadAllText(full, Encoding.UTF8); }
            catch (Exception ex) { codeBox.Text = "не смог прочитать: " + ex.Message; return; }

            bool tooBig = text.Length > 150000;
            if (text.Length > 600000)
                text = text.Substring(0, 600000) + "\n\n... файл слишком большой, показано начало";

            suppressDirty = true;
            codeBox.Text = text;
            if (!tooBig) HighlightJava(text);          // большие файлы не подсвечиваем — иначе окно подвисает
            suppressDirty = false;

            currentFile = full;
            currentArchiveEntry = "";
            dirty = false;
            shownIndex = index;
            lblFile.Text = "  " + rel + "   (" + text.Length + " символов) — можно править, Ctrl+S сохранит";
        }

        private bool suppressDirty = false;
        private bool ignoreSelection = false;

        private void SaveCode()
        {
            // правка файла внутри архива: пишем обратно в zip
            if (archiveMode && currentArchiveEntry != "")
            {
                try
                {
                    ReplaceZipEntry(jarPath, currentArchiveEntry, codeBox.Text);
                    dirty = false;
                    lblFile.Text = "  " + currentArchiveEntry + "  — записано в архив";
                    Say("Сохранено в архив: " + currentArchiveEntry, Color.LightGreen);
                }
                catch (Exception ex)
                {
                    Say("Не смог записать в архив: " + ex.Message, Color.OrangeRed);
                }
                return;
            }

            if (currentFile == "" || !File.Exists(currentFile))
            {
                Say("Нечего сохранять: открой класс слева.", Color.Orange);
                return;
            }
            try
            {
                File.WriteAllText(currentFile, codeBox.Text, new UTF8Encoding(false));
                dirty = false;
                string rel = Relativize(OutDir(), currentFile);
                HighlightJava(codeBox.Text);
                lblFile.Text = "  " + rel + "  — сохранено (" + codeBox.Text.Length + " символов)";
                Say("Сохранено: " + rel, Color.LightGreen);
            }
            catch (Exception ex)
            {
                Say("Не смог сохранить: " + ex.Message, Color.OrangeRed);
            }
        }

        private static readonly string[] JavaKeywords = new[]
        {
            "public","private","protected","static","final","abstract","class","interface","enum",
            "void","int","long","short","byte","char","boolean","float","double","var",
            "new","return","if","else","for","while","do","switch","case","default","break","continue",
            "try","catch","finally","throw","throws","extends","implements","import","package",
            "this","super","null","true","false","instanceof","synchronized","volatile","transient"
        };

        private void HighlightJava(string text)
        {
            Color normal = Color.FromArgb(212, 212, 212);
            Color keywordColor = Color.FromArgb(86, 156, 214);
            Color stringColor = Color.FromArgb(206, 145, 120);
            Color commentColor = Color.FromArgb(106, 153, 85);
            Color numberColor = Color.FromArgb(181, 206, 168);

            codeBox.SelectAll();
            codeBox.SelectionColor = normal;
            codeBox.Select(0, 0);

            try
            {
                foreach (Match m in Regex.Matches(text, @"//[^\n]*|/\*.*?\*/", RegexOptions.Singleline))
                {
                    codeBox.Select(m.Index, m.Length);
                    codeBox.SelectionColor = commentColor;
                }
                foreach (Match m in Regex.Matches(text, "\"([^\"\\\\]|\\\\.)*\""))
                {
                    codeBox.Select(m.Index, m.Length);
                    codeBox.SelectionColor = stringColor;
                }
                foreach (Match m in Regex.Matches(text, @"\b\d+[lLfFdD]?\b"))
                {
                    codeBox.Select(m.Index, m.Length);
                    codeBox.SelectionColor = numberColor;
                }
                foreach (Match m in Regex.Matches(text, @"\b(" + string.Join("|", JavaKeywords) + @")\b"))
                {
                    codeBox.Select(m.Index, m.Length);
                    codeBox.SelectionColor = keywordColor;
                }
            }
            catch { }

            codeBox.Select(0, 0);
        }

        /// <summary>Собирает classpath: исходный jar + все .jar из папки libs рядом с исходниками.</summary>
        private string СобратьClasspath(string srcDir, string classesDir)
        {
            var части = new List<string>();
            if (jarPath != "" && File.Exists(jarPath) && jarPath.ToLowerInvariant().EndsWith(".jar"))
                части.Add(jarPath);

            string родитель = Path.GetDirectoryName(srcDir.TrimEnd('\\')) ?? "";
            string свои = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "libs");
            string[] места = new[]
            {
                Path.Combine(srcDir, "libs"),
                Path.Combine(srcDir, "lib"),
                Path.Combine(родитель, "libs"),
                Path.Combine(родитель, "lib"),
                свои
            };
            foreach (var место in места)
            {
                if (!Directory.Exists(место)) continue;
                foreach (var j in Directory.GetFiles(место, "*.jar", SearchOption.TopDirectoryOnly))
                    if (!части.Contains(j)) части.Add(j);
            }
            части.Add(classesDir);
            return string.Join(";", части);
        }

        /// <summary>Путь в вид Windows: без прямых слэшей, иначе csc принимает их за опции.</summary>
        private static string WinPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            string p = path.Replace('/', '\\');
            try { p = Path.GetFullPath(p); } catch { }
            return p;
        }

        /// <summary>csc.exe из .NET Framework 4.x.</summary>
        private static string FindCsc()
        {
            string[] пути =
            {
                @"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
                @"C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe"
            };
            foreach (var p in пути) if (File.Exists(p)) return p;

            string pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in pathVar.Split(';'))
            {
                if (dir.Trim() == "") continue;
                string c = Path.Combine(dir.Trim(), "csc.exe");
                if (File.Exists(c)) return c;
            }
            return "";
        }

        private static void ДобавитьСсылки(List<string> ссылки, string код, string признак, params string[] сборки)
        {
            if (код.IndexOf(признак, StringComparison.Ordinal) < 0) return;
            foreach (var с in сборки) if (!ссылки.Contains(с)) ссылки.Add(с);
        }

        /// <summary>Собирает .cs в .exe через csc. Возвращает 0 при успехе.</summary>
        internal static int CompileCs(string srcFile, string outExe, out string log)
        {
            log = "";
            srcFile = WinPath(srcFile);
            outExe = WinPath(outExe);
            if (!File.Exists(srcFile)) { log = "нет файла: " + srcFile; return 1; }

            string csc = FindCsc();
            if (csc == "") { log = "csc.exe не найден (нужен .NET Framework 4.x)"; return 1; }

            string папка = Path.GetDirectoryName(srcFile);
            string код = File.ReadAllText(srcFile);

            // окно или консоль — по признакам WinForms
            bool окно = код.Contains("System.Windows.Forms") || код.Contains("Application.Run");

            if (outExe == "")
            {
                outExe = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath),
                                      "собранное", Path.GetFileNameWithoutExtension(srcFile) + ".exe");
            }
            Directory.CreateDirectory(Path.GetDirectoryName(outExe));

            var ссылки = new List<string>();
            ДобавитьСсылки(ссылки, код, "System.Windows.Forms", "System.Windows.Forms.dll");
            ДобавитьСсылки(ссылки, код, "System.Drawing", "System.Drawing.dll");
            ДобавитьСсылки(ссылки, код, "System.IO.Compression", "System.IO.Compression.dll", "System.IO.Compression.FileSystem.dll");
            ДобавитьСсылки(ссылки, код, "System.Xml", "System.Xml.dll");
            ДобавитьСсылки(ссылки, код, "System.Net.Http", "System.Net.Http.dll");
            ДобавитьСсылки(ссылки, код, "System.Web", "System.Web.dll");
            ДобавитьСсылки(ссылки, код, "System.Management", "System.Management.dll");
            ДобавитьСсылки(ссылки, код, "System.ServiceProcess", "System.ServiceProcess.dll");

            // иконка: icon.ico рядом, иначе единственный .ico в папке
            string иконка = "";
            try
            {
                string прямая = Path.Combine(папка, "icon.ico");
                if (File.Exists(прямая)) иконка = прямая;
                else
                {
                    var ико = Directory.GetFiles(папка, "*.ico");
                    if (ико.Length == 1) иконка = ико[0];
                }
            }
            catch { }

            // все .cs из папки — чтобы собрались partial-классы и несколько файлов
            var файлы = Directory.GetFiles(папка, "*.cs", SearchOption.TopDirectoryOnly).OrderBy(f => f).ToList();
            if (!файлы.Contains(srcFile)) файлы.Insert(0, srcFile);

            var аргументы = new StringBuilder();
            аргументы.Append("-nologo -optimize+ -codepage:65001 ");
            аргументы.Append(окно ? "-target:winexe " : "-target:exe ");
            if (иконка != "") аргументы.Append("-win32icon:\"").Append(иконка).Append("\" ");
            аргументы.Append("-out:\"").Append(outExe).Append("\" ");
            foreach (var с in ссылки) аргументы.Append("-r:").Append(с).Append(' ');
            foreach (var f in файлы) аргументы.Append('"').Append(f).Append("\" ");

            var psi = new ProcessStartInfo(csc)
            {
                Arguments = аргументы.ToString(),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            var вывод = new StringBuilder();
            using (var p = Process.Start(psi))
            {
                p.OutputDataReceived += (s, e) => { if (e.Data != null) вывод.AppendLine(e.Data); };
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) вывод.AppendLine(e.Data); };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                p.WaitForExit();
                log = вывод.ToString();
                if (p.ExitCode != 0 || !File.Exists(outExe)) return 1;
            }
            return 0;
        }

        private void BuildExe()
        {
            string src = (currentFile != "" && currentFile.ToLowerInvariant().EndsWith(".cs")) ? currentFile : "";

            if (src == "")
            {
                using (var d = new OpenFileDialog())
                {
                    d.Filter = "Исходник C# (*.cs)|*.cs|Все файлы (*.*)|*.*";
                    d.Title = "Выбери .cs — соберу из него .exe";
                    if (d.ShowDialog() != DialogResult.OK) return;
                    src = d.FileName;
                }
            }

            Say("");
            Say("Собираю .exe из " + Path.GetFileName(src), Color.MediumPurple);

            Cursor = Cursors.WaitCursor;
            try
            {
                string log;
                int код = CompileCs(src, "", out log);

                if (код != 0)
                {
                    int ошибок = Regex.Matches(log, @"error CS\d+").Count;
                    Say("Не собралось" + (ошибок > 0 ? ", ошибок: " + ошибок : ""), Color.Red);
                    int показано = 0;
                    foreach (var line in log.Split('\n'))
                    {
                        if (line.Contains("error CS") && показано < 20)
                        {
                            Say("  " + line.Trim(), Color.OrangeRed);
                            показано++;
                        }
                    }
                    if (показано == 0 && log.Trim() != "") Say("  " + log.Trim().Split('\n')[0], Color.OrangeRed);
                    return;
                }

                string outExe = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath),
                                             "собранное", Path.GetFileNameWithoutExtension(src) + ".exe");
                var fi = new FileInfo(outExe);
                Say("Готово: " + outExe, Color.LightGreen);
                Say("  " + (fi.Length / 1024.0).ToString("0.0") + " КБ", Color.Gray);
                try { Process.Start("explorer.exe", "/select,\"" + outExe + "\""); } catch { }
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        private void BuildJar()
        {
            string srcDir = currentFile != ""
                ? Path.GetDirectoryName(currentFile)
                : "";

            // если ничего не открыто — спросим папку с исходниками
            if (srcDir == "" || !Directory.Exists(srcDir))
            {
                using (var d = new FolderBrowserDialog())
                {
                    d.Description = "Папка с .java (например, декомпилированное/ИмяПлагина)";
                    if (d.ShowDialog() != DialogResult.OK) return;
                    srcDir = d.SelectedPath;
                }
            }

            var java = Directory.GetFiles(srcDir, "*.java", SearchOption.AllDirectories);
            if (java.Length == 0)
            {
                Say("В папке нет .java: " + srcDir, Color.OrangeRed);
                return;
            }

            string javac = FindJavac();
            if (javac == "")
            {
                Say("javac не найден — нужен JDK, а не JRE.", Color.OrangeRed);
                return;
            }

            string classesDir = Path.Combine(Path.GetTempPath(), "JarTool_build",
                                             Path.GetFileName(srcDir.TrimEnd('\\')));
            try { if (Directory.Exists(classesDir)) Directory.Delete(classesDir, true); } catch { }
            Directory.CreateDirectory(classesDir);

            string cp = СобратьClasspath(srcDir, classesDir);

            Say("");
            Say("Собираю: " + java.Length + " файлов .java", Color.MediumPurple);

            string argsFile = Path.Combine(Path.GetTempPath(), "JarTool_sources.txt");
            var sb = new StringBuilder();
            foreach (var f in java) sb.AppendLine("\"" + f.Replace('\\', '/') + "\"");
            File.WriteAllText(argsFile, sb.ToString(), new UTF8Encoding(false));

            var psi = new ProcessStartInfo(javac)
            {
                Arguments = "-J-Dfile.encoding=UTF-8 -J-Dsun.stdout.encoding=UTF-8 "
                          + "-encoding UTF-8 -nowarn -d \"" + classesDir + "\" -cp \"" + cp + "\" @\"" + argsFile + "\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            var errors = new StringBuilder();
            using (var p = Process.Start(psi))
            {
                p.OutputDataReceived += (s, e) => { if (e.Data != null) errors.AppendLine(e.Data); };
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) errors.AppendLine(e.Data); };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                p.WaitForExit();
            }

            string текст = errors.ToString();
            int ошибок = Regex.Matches(текст, @":\s*error:").Count;

            if (ошибок > 0)
            {
                Say("Компиляция не прошла, ошибок: " + ошибок, Color.Red);
                int показано = 0;
                foreach (var line in текст.Split('\n'))
                {
                    if (line.Contains("error:") && показано < 25)
                    {
                        Say("  " + line.Trim(), Color.OrangeRed);
                        показано++;
                    }
                }
                if (ошибок > 25) Say("  ... ещё " + (ошибок - 25) + " ошибок", Color.Gray);
                Say("Классы всё равно могут быть собраны частично: " + classesDir, Color.Gray);
                return;
            }

            // ресурсы (assets, plugin.yml, fabric.mod.json) кладём рядом с классами
            int ресурсов = 0;
            foreach (var f in Directory.GetFiles(srcDir, "*", SearchOption.AllDirectories))
            {
                string ext = Path.GetExtension(f).ToLowerInvariant();
                if (ext == ".java" || ext == ".class" || ext == ".jar") continue;
                string rel = f.Substring(srcDir.Length).TrimStart('\\');
                string dst = Path.Combine(classesDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                File.Copy(f, dst, true);
                ресурсов++;
            }

            string jarExe = FindJarTool();
            if (jarExe == "")
            {
                Say("jar.exe не найден (нужен JDK). Классы лежат в " + classesDir, Color.OrangeRed);
                return;
            }

            string имя = Path.GetFileName(srcDir.TrimEnd('\\'));
            string outJar = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath),
                                         "собранное", имя + ".jar");
            Directory.CreateDirectory(Path.GetDirectoryName(outJar));
            if (File.Exists(outJar)) File.Delete(outJar);

            var psi2 = new ProcessStartInfo(jarExe)
            {
                Arguments = "cf \"" + outJar + "\" -C \"" + classesDir + "\" .",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using (var p = Process.Start(psi2))
            {
                p.WaitForExit();
                if (p.ExitCode != 0)
                {
                    Say("jar не собрался: " + p.StandardError.ReadToEnd(), Color.Red);
                    return;
                }
            }

            long размер = new FileInfo(outJar).Length;
            Say("Готово: " + outJar, Color.LightGreen);
            Say("  классов: " + Directory.GetFiles(classesDir, "*.class", SearchOption.AllDirectories).Length
                + "  •  ресурсов: " + ресурсов
                + "  •  " + (размер / 1024.0).ToString("0.0") + " КБ", Color.Gray);
            try { Process.Start("explorer.exe", "/select,\"" + outJar + "\""); } catch { }
        }

        private void CopyCode()
        {
            if (codeBox.Text.Length == 0) { Say("Код ещё не показан.", Color.Orange); return; }
            try
            {
                Clipboard.SetText(codeBox.Text);
                Say("Код скопирован в буфер обмена.", Color.LightGreen);
            }
            catch (Exception ex) { Say("Не удалось скопировать: " + ex.Message, Color.OrangeRed); }
        }

        private void OpenOutput()
        {
            if (jarPath == "") return;
            string outDir = OutDir();
            if (Directory.Exists(outDir)) Process.Start("explorer.exe", "\"" + outDir + "\"");
            else Say("Пока нечего открывать — сначала декомпилируй.", Color.Orange);
        }

        // ---------- проверка на подозрительное ----------

        private static readonly string[] SevereTokens = new[]
        {
            "ProcessBuilder", "cmd.exe", "powershell", "reg add", "schtasks",
            "URLClassLoader", "defineClass", "System.load", "/bin/sh",
            "HKEY_CURRENT_USER", "AppData\\Roaming", "java/net/Socket"
        };

        private static readonly string[] MediumTokens = new[]
        {
            "java/net/URL", "FileOutputStream", "Base64", "setAccessible",
            "javax/crypto", "sun/misc/Unsafe", "wget ", "curl ", "osascript", "vbs"
        };

        private static readonly string[] LightTokens = new[]
        {
            "java/lang/Runtime", "getRuntime", "windows/System32"
        };

        internal static void Analyze(string jarPath, bool collectNames,
                                     out Dictionary<string, int> hits,
                                     out Dictionary<string, List<string>> where,
                                     out HashSet<string> urls,
                                     out List<string> binaries,
                                     out int classCount)
        {
            hits = new Dictionary<string, int>();
            where = new Dictionary<string, List<string>>();
            urls = new HashSet<string>();
            binaries = new List<string>();
            classCount = 0;

            using (var zip = ZipFile.OpenRead(jarPath))
            {
                foreach (var e in zip.Entries)
                {
                    string n = e.FullName.ToLowerInvariant();
                    if (n.EndsWith("/")) continue;

                    if (n.EndsWith(".exe") || n.EndsWith(".dll") || n.EndsWith(".so") ||
                        n.EndsWith(".dylib") || n.EndsWith(".bat") || n.EndsWith(".cmd") ||
                        n.EndsWith(".ps1") || n.EndsWith(".vbs"))
                        binaries.Add(e.FullName);

                    bool interesting = n.EndsWith(".class") || n.EndsWith(".json") ||
                                       n.EndsWith(".js") || n.EndsWith(".properties");
                    if (!interesting) continue;
                    if (n.EndsWith(".class")) classCount++;
                    if (e.Length > 12 * 1024 * 1024) continue;

                    byte[] buf;
                    using (var s = e.Open())
                    using (var ms = new MemoryStream()) { s.CopyTo(ms); buf = ms.ToArray(); }
                    string text = Encoding.UTF8.GetString(buf);

                    foreach (var tok in SevereTokens.Concat(MediumTokens).Concat(LightTokens))
                    {
                        if (text.IndexOf(tok, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        hits[tok] = hits.ContainsKey(tok) ? hits[tok] + 1 : 1;
                        if (collectNames && SevereTokens.Contains(tok))
                        {
                            if (!where.ContainsKey(tok)) where[tok] = new List<string>();
                            if (where[tok].Count < 5) where[tok].Add(e.FullName.Replace(".class", ""));
                        }
                    }

                    foreach (Match m in Regex.Matches(text, @"https?://[a-zA-Z0-9\.\-/_%\?=&#~]{4,90}"))
                        if (urls.Count < 40) urls.Add(m.Value);
                }
            }
        }

        internal static int RiskScore(Dictionary<string, int> hits, HashSet<string> urls, List<string> binaries)
        {
            int severe = hits.Keys.Count(k => SevereTokens.Contains(k));
            int medium = hits.Keys.Count(k => MediumTokens.Contains(k));
            int light = hits.Keys.Count(k => LightTokens.Contains(k));
            int score = severe * 18 + medium * 5 + light * 1 + binaries.Count * 25 + (urls.Count > 0 ? 8 : 0);
            return Math.Min(100, score);
        }

        private void ScanAndShow()
        {
            if (jarPath == "") { Say("Сначала выбери .jar", Color.OrangeRed); return; }

            Say("");
            Say("=== Проверка " + Path.GetFileName(jarPath) + " ===", Color.MediumPurple);

            Dictionary<string, int> hits;
            Dictionary<string, List<string>> where;
            HashSet<string> urls;
            List<string> binaries;
            int classCount;

            Analyze(jarPath, true, out hits, out where, out urls, out binaries, out classCount);
            int score = RiskScore(hits, urls, binaries);

            if (hits.Count == 0 && binaries.Count == 0)
                Say("Подозрительных признаков не нашёл в " + classCount + " классах.", Color.LightGreen);
            else
            {
                Say("Проверил " + classCount + " классов, что нашлось:", Color.White);
                var ordered = hits.OrderBy(kv => SevereTokens.Contains(kv.Key) ? 0
                                               : MediumTokens.Contains(kv.Key) ? 1 : 2)
                                  .ThenByDescending(kv => kv.Value);
                foreach (var kv in ordered)
                {
                    Color c = SevereTokens.Contains(kv.Key) ? Color.Red
                            : MediumTokens.Contains(kv.Key) ? Color.Orange : Color.Gray;
                    string mark = SevereTokens.Contains(kv.Key) ? "!!" : MediumTokens.Contains(kv.Key) ? " !" : "  ";
                    Say(string.Format("{0} {1,-22} в {2} файл(ах)", mark, kv.Key, kv.Value), c);

                    if (where.ContainsKey(kv.Key))
                        foreach (var w in where[kv.Key]) Say("       └ " + w, Color.DimGray);
                }
            }

            if (urls.Count > 0)
            {
                Say("");
                Say("Ссылки внутри (" + urls.Count + "):", Color.Gray);
                foreach (var u in urls.Take(15)) Say("  " + u, Color.DimGray);
            }

            if (binaries.Count > 0)
            {
                Say("");
                Say("В АРХИВЕ ЛЕЖАТ ИСПОЛНЯЕМЫЕ ФАЙЛЫ:", Color.Red);
                foreach (var b in binaries) Say("  " + b, Color.Red);
            }

            Say("");
            string verdict = score == 0 ? "чисто" :
                             score < 20 ? "нормально: только обычные библиотечные вызовы" :
                             score < 50 ? "есть на что посмотреть — открой помеченные классы" :
                                          "много опасных признаков — не запускай, пока не прочитаешь код";
            Say("Оценка риска: " + score + "/100 — " + verdict,
                score < 20 ? Color.LightGreen : score < 50 ? Color.Orange : Color.Red);
        }

        internal static int CliDecompile(string jar, string outDir)
        {
            string cfr = EnsureCfr();
            string java = FindJava();
            if (cfr == "") { Console.WriteLine("декомпилятор не найден"); return 1; }
            if (java == "") { Console.WriteLine("java не найдена"); return 1; }

            RunOnce(java, cfr, jar, outDir);
            int nested = 0;
            foreach (var nj in ExtractNestedJarsFrom(jar))
            {
                string baseName = Path.GetFileNameWithoutExtension(nj);
                if (baseName.EndsWith(".jar")) baseName = Path.GetFileNameWithoutExtension(baseName);
                Console.WriteLine("  вложенный: " + Path.GetFileName(nj));
                RunOnce(java, cfr, nj, Path.Combine(outDir, baseName));
                nested++;
            }

            int files = Directory.Exists(outDir)
                ? Directory.GetFiles(outDir, "*.java", SearchOption.AllDirectories).Length : 0;
            Console.WriteLine("вложенных jar: " + nested);
            Console.WriteLine("файлов .java: " + files);
            return 0;
        }

        private static void RunOnce(string java, string cfr, string input, string outDir)
        {
            var psi = new ProcessStartInfo(java)
            {
                Arguments = "-jar \"" + cfr + "\" \"" + input + "\" --outputdir \"" + outDir + "\" --silent true",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using (var p = Process.Start(psi)) { p.WaitForExit(); }
        }

        internal static int CliDecompileExe(string input, string outDir)
        {
            Directory.CreateDirectory(outDir);
            var psi = IsManaged(input) ? BuildIlspy(input, outDir) : null;
            if (psi != null)
            {
                using (var p = Process.Start(psi)) { p.WaitForExit(); }
                int cs = Directory.GetFiles(outDir, "*.cs", SearchOption.AllDirectories).Length;
                Console.WriteLine("файлов .cs: " + cs);
            }
            else
            {
                Console.WriteLine("нативный файл: C#-кода нет, только строки");
            }
            Console.WriteLine("строк: " + DumpStringsFrom(input, outDir));
            return 0;
        }

        /// <summary>В winexe консоли может не быть — установка кодировки падает, глушим.</summary>
        private static void TryUtf8Console()
        {
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }
        }

        internal static int CliContents(string path, string entry)
        {
            if (!File.Exists(path)) { Console.WriteLine("нет файла: " + path); return 1; }

            if (!IsZipFile(path))
            {
                var data = File.ReadAllBytes(path);
                Console.WriteLine("не архив, " + data.Length + " байт");
                if (LooksLikeText(data))
                {
                    string t = DecodeText(data);
                    Console.WriteLine(t.Length > 4000 ? t.Substring(0, 4000) : t);
                    return 0;
                }
                Console.WriteLine("двоичный файл");
                return 0;
            }

            using (var zip = ZipFile.OpenRead(path))
            {
                if (entry == "")
                {
                    foreach (var e in zip.Entries)
                    {
                        if (e.FullName.EndsWith("/")) continue;
                        Console.WriteLine(e.FullName + "  (" + e.Length + " байт)");
                    }
                    return 0;
                }

                var ent = zip.GetEntry(entry);
                if (ent == null) { Console.WriteLine("нет такого файла внутри: " + entry); return 1; }
                byte[] buf;
                using (var s = ent.Open())
                using (var ms = new MemoryStream()) { s.CopyTo(ms); buf = ms.ToArray(); }

                if (LooksLikeText(buf))
                {
                    string t = DecodeText(buf);
                    Console.WriteLine(t.Length > 6000 ? t.Substring(0, 6000) : t);
                }
                else
                {
                    Console.WriteLine("двоичный, " + buf.Length + " байт");
                }
                return 0;
            }
        }

        internal static int CliBuild(string srcDir, string outJar)
        {
            srcDir = WinPath(srcDir);
            outJar = WinPath(outJar);
            if (!Directory.Exists(srcDir))
            {
                Console.WriteLine("нет папки: " + srcDir);
                return 1;
            }
            var java = Directory.GetFiles(srcDir, "*.java", SearchOption.AllDirectories);
            if (java.Length == 0)
            {
                Console.WriteLine("в папке нет .java");
                return 1;
            }

            string javac = FindJavac();
            string jarExe = FindJarTool();
            if (javac == "" || jarExe == "")
            {
                Console.WriteLine("нужен JDK (javac и jar)");
                return 1;
            }

            string classesDir = Path.Combine(Path.GetTempPath(), "JarTool_build",
                                             Path.GetFileName(srcDir.TrimEnd('\\')));
            try { if (Directory.Exists(classesDir)) Directory.Delete(classesDir, true); } catch { }
            Directory.CreateDirectory(classesDir);

            string argsFile = Path.Combine(Path.GetTempPath(), "JarTool_sources.txt");
            var sb = new StringBuilder();
            foreach (var f in java) sb.AppendLine("\"" + f.Replace('\\', '/') + "\"");
            File.WriteAllText(argsFile, sb.ToString(), new UTF8Encoding(false));

            Console.WriteLine("файлов .java: " + java.Length);
            string cliCp = Environment.GetEnvironmentVariable("JARTOOL_CLASSPATH") ?? "";
            if (cliCp == "")
            {
                // jar-ы из папки libs рядом с исходниками
                var jars = new List<string>();
                string родитель = Path.GetDirectoryName(srcDir.TrimEnd('\\')) ?? "";
                foreach (var место in new[]
                {
                    Path.Combine(srcDir, "libs"),
                    Path.Combine(srcDir, "lib"),
                    Path.Combine(родитель, "libs"),
                    Path.Combine(родитель, "lib"),
                    Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "libs")
                })
                    if (Directory.Exists(место)) jars.AddRange(Directory.GetFiles(место, "*.jar"));
                if (jars.Count > 0) cliCp = string.Join(";", jars) + ";" + classesDir;
                else cliCp = classesDir;
            }

            var psi = new ProcessStartInfo(javac)
            {
                Arguments = "-J-Dfile.encoding=UTF-8 -J-Dsun.stdout.encoding=UTF-8 "
                          + "-encoding UTF-8 -nowarn -d \"" + classesDir + "\" -cp \"" + cliCp + "\" @\"" + argsFile + "\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            var errors = new StringBuilder();
            using (var p = Process.Start(psi))
            {
                p.OutputDataReceived += (s, e) => { if (e.Data != null) errors.AppendLine(e.Data); };
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) errors.AppendLine(e.Data); };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                p.WaitForExit();
            }
            string вывод = errors.ToString();
            int ошибок = Regex.Matches(вывод, @"error:").Count;
            if (ошибок > 0 || !вывод.Trim().Equals(""))
            {
                Console.WriteLine("=== вывод javac ===");
                foreach (var line in вывод.Split('\n')) { if (line.Trim() != "") Console.WriteLine("  " + line.Trim()); }
            }
            if (ошибок > 0)
            {
                Console.WriteLine("ошибок компиляции: " + ошибок);
                int показано = 0;
                foreach (var line in errors.ToString().Split('\n'))
                {
                    if (line.Contains("error:") && показано < 15)
                    {
                        Console.WriteLine("  " + line.Trim());
                        показано++;
                    }
                }
                return 1;
            }

            foreach (var f in Directory.GetFiles(srcDir, "*", SearchOption.AllDirectories))
            {
                string ext = Path.GetExtension(f).ToLowerInvariant();
                if (ext == ".java" || ext == ".class" || ext == ".jar") continue;
                string rel = f.Substring(srcDir.Length).TrimStart('\\');
                string dst = Path.Combine(classesDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                File.Copy(f, dst, true);
            }

            if (outJar == "")
                outJar = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath),
                                      "собранное", Path.GetFileName(srcDir.TrimEnd('\\')) + ".jar");
            Directory.CreateDirectory(Path.GetDirectoryName(outJar));
            if (File.Exists(outJar)) File.Delete(outJar);

            var psi2 = new ProcessStartInfo(jarExe)
            {
                Arguments = "cf \"" + outJar + "\" -C \"" + classesDir + "\" .",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using (var p = Process.Start(psi2))
            {
                p.WaitForExit();
                if (p.ExitCode != 0)
                {
                    Console.WriteLine("jar не собрался: " + p.StandardError.ReadToEnd());
                    return 1;
                }
            }

            Console.WriteLine("готово: " + outJar);
            Console.WriteLine("классов: " + Directory.GetFiles(classesDir, "*.class", SearchOption.AllDirectories).Length);
            Console.WriteLine("размер: " + new FileInfo(outJar).Length + " байт");
            return 0;
        }

        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length >= 1 && args[0] == "--selftest")
            {
                TryUtf8Console();
                string cfr = EnsureCfr();
                Console.WriteLine("вшитый декомпилятор: " + (cfr == "" ? "НЕ НАЙДЕН" : cfr));
                if (cfr != "") Console.WriteLine("размер: " + new FileInfo(cfr).Length + " байт");
                Console.WriteLine("java: " + (FindJava() == "" ? "НЕ НАЙДЕНА" : FindJava()));
                var значок = LoadAppIcon();
                Console.WriteLine("иконка окна: " + (значок == null ? "НЕ ЗАГРУЖЕНА" : значок.Width + "x" + значок.Height + " ok"));
                Console.WriteLine("csc для сборки .exe: " + (FindCsc() == "" ? "не найден" : FindCsc()));
                return cfr == "" ? 1 : 0;
            }

            if (args.Length >= 3 && args[0] == "--exe")
            {
                TryUtf8Console();
                return CliDecompileExe(args[1], args[2]);
            }

            if (args.Length >= 3 && args[0] == "--decompile")
            {
                TryUtf8Console();
                return CliDecompile(args[1], args[2]);
            }

            if (args.Length >= 2 && args[0] == "--scan")
            {
                var s = new Scanner(args[1]);
                s.Run();
                return 0;
            }

            if (args.Length >= 2 && args[0] == "--build")
            {
                TryUtf8Console();
                return CliBuild(args[1], args.Length >= 3 ? args[2] : "");
            }

            if (args.Length >= 2 && args[0] == "--build-exe")
            {
                TryUtf8Console();
                string log;
                int r = CompileCs(args[1], args.Length >= 3 ? args[2] : "", out log);
                if (r != 0)
                {
                    Console.WriteLine(log.Trim());
                    return 1;
                }
                Console.WriteLine("готово");
                return 0;
            }

            if (args.Length >= 2 && args[0] == "--contents")
            {
                TryUtf8Console();
                return CliContents(args[1], args.Length >= 3 ? args[2] : "");
            }

            Application.EnableVisualStyles();
            Application.Run(new MainForm());
            return 0;
        }
    }

    public class Scanner
    {
        private readonly string jarPath;

        public Scanner(string path) { jarPath = path; }

        public void Run()
        {
            Console.WriteLine("=== " + Path.GetFileName(jarPath) + " ===");

            Dictionary<string, int> hits;
            Dictionary<string, List<string>> where;
            HashSet<string> urls;
            List<string> bins;
            int classes;

            MainForm.Analyze(jarPath, true, out hits, out where, out urls, out bins, out classes);
            int risk = MainForm.RiskScore(hits, urls, bins);

            Console.WriteLine("классов: " + classes);
            foreach (var kv in hits.OrderByDescending(x => x.Value))
                Console.WriteLine("  " + kv.Key + " x" + kv.Value);
            foreach (var u in urls.Take(10)) Console.WriteLine("  url: " + u);
            foreach (var b in bins) Console.WriteLine("  ФАЙЛ: " + b);
            Console.WriteLine("риск: " + risk + "/100");
        }
    }
}
