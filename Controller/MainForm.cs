using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace FullHWIDTempEngine
{
    public sealed class MainForm : Form
    {
        private static readonly Color BgWindow = Color.FromArgb(11, 14, 20);          // #0B0E14
        private static readonly Color BgCard = Color.FromArgb(17, 22, 31);            // #11161F
        private static readonly Color BorderCard = Color.FromArgb(30, 38, 51);        // #1E2633
        private static readonly Color DividerRow = Color.FromArgb(24, 32, 44);        // #18202C
        private static readonly Color FillRowHover = Color.FromArgb(22, 30, 43);      // #161E2B
        private static readonly Color TextPrimary = Color.FromArgb(230, 237, 243);    // #E6EDF3
        private static readonly Color TextWhite = Color.FromArgb(255, 255, 255);      // #FFFFFF
        private static readonly Color TextLabel = Color.FromArgb(125, 138, 153);      // #7D8A99
        private static readonly Color TextSubtitle = Color.FromArgb(110, 122, 138);   // #6E7A8A
        private static readonly Color TextMeta = Color.FromArgb(100, 116, 139);       // #64748B
        private static readonly Color AccentCyan = Color.FromArgb(56, 189, 248);      // #38BDF8
        private static readonly Color AccentCyanHover = Color.FromArgb(86, 204, 242); // #56CCF2
        private static readonly Color BtnSecondaryBg = Color.FromArgb(22, 29, 40);    // #161D28
        private static readonly Color BtnSecondaryHover = Color.FromArgb(30, 39, 54);
        private static readonly Color BtnSecondaryBorder = Color.FromArgb(40, 51, 69);// #283345
        private static readonly Color StatusReadyGreen = Color.FromArgb(34, 197, 94); // #22C55E
        private static readonly Color StatusScanAmber = Color.FromArgb(245, 158, 11); // #F59E0B
        private static readonly Color StatusPendingAmber = Color.FromArgb(251, 191, 36); // #FBBF24
        private static readonly Color StatusSlate = Color.FromArgb(148, 163, 184);     // #94A3B8
        private static readonly Color StatusErrorRed = Color.FromArgb(248, 113, 113);  // #F87171
        private static readonly Color ChangedDotEmerald = Color.FromArgb(52, 211, 153);// #34D399
        private static readonly Color ChangedTextMint = Color.FromArgb(110, 231, 183);// #6EE7B7
        private static readonly Color FooterBg = Color.FromArgb(9, 12, 17);           // #090C11

        private readonly record struct CategoryTheme(Color Accent, Color BadgeBg);

        private static CategoryTheme GetCategoryTheme(string sectionName) => sectionName switch
        {
            "Disks" => new CategoryTheme(Color.FromArgb(56, 189, 248), Color.FromArgb(14, 41, 58)),     // #38BDF8 / #0E293A
            "SMBIOS" => new CategoryTheme(Color.FromArgb(129, 140, 248), Color.FromArgb(27, 31, 59)),   // #818CF8 / #1B1F3B
            "Network" => new CategoryTheme(Color.FromArgb(45, 212, 191), Color.FromArgb(13, 43, 42)),   // #2DD4BF / #0D2B2A
            "System" => new CategoryTheme(Color.FromArgb(251, 191, 36), Color.FromArgb(46, 36, 17)),    // #FBBF24 / #2E2411
            "Volumes" => new CategoryTheme(Color.FromArgb(96, 165, 250), Color.FromArgb(19, 37, 62)),   // #60A5FA / #13253E
            "Monitor" => new CategoryTheme(Color.FromArgb(244, 114, 182), Color.FromArgb(46, 22, 38)),  // #F472B6 / #2E1626
            _ => new CategoryTheme(AccentCyan, Color.FromArgb(14, 41, 58))
        };

        private readonly HeaderPanel _headerPanel;
        private readonly CategoryJumpBar _jumpBar;
        private readonly DarkActionButton _btnApply;
        private readonly DarkActionButton _btnRevert;
        private readonly DarkActionButton _btnCopyAll;
        private readonly DarkActionButton _btnRefresh;
        private DarkActionButton _btnDeepClean;
        private ComboBox _cmbCleanTier;
        private TextBox _txtGameDir;
        private DarkActionButton _btnBrowseGameDir;
        private TextBox _txtDeepCleanResults;
        private Panel _deepCleanPanel;
        private readonly SmoothCardContainer _scrollContainer;
        private readonly FooterBar _footerBar;
        private readonly SectionCardControl[] _cards;
        private readonly System.Windows.Forms.Timer _feedbackTimer;
        private readonly Font _formFont;
        private readonly WheelScrollFilter _wheelFilter;

        private HardwareIdentitySnapshot _baselineSnapshot;
        private HardwareIdentitySnapshot _currentSnapshot;
        private bool _isScanning;
        private bool _isOperating;
        private bool _isDeepCleaning;
        private bool _showChangedOnly;
        private string _logPath;
        private string _customReadyText;
        private CancellationTokenSource _scanCts;
        private CancellationTokenSource _opCts;
        private CancellationTokenSource _deepCleanCts;

        public MainForm()
        {
            Text = "FullHWIDTempEngine — Hardware Identity";
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = BgWindow;
            ForeColor = TextPrimary;
            _formFont = new Font("Segoe UI", 9.5f, FontStyle.Regular, GraphicsUnit.Point);
            Font = _formFont;
            Size = new Size(1060, 800);
            MinimumSize = new Size(860, 560);
            StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true;

            _feedbackTimer = new System.Windows.Forms.Timer { Interval = 1800 };
            _feedbackTimer.Tick += (_, _) =>
            {
                _feedbackTimer.Stop();
                RestoreFooterReadyState();
            };

            _btnApply = new DarkActionButton(ActionButtonStyle.PrimaryCyan) { Text = "APPLY" };
            _btnApply.Click += async (_, _) => await RunApplyAsync();

            _btnRevert = new DarkActionButton(ActionButtonStyle.SecondaryDark) { Text = "REVERT" };
            _btnRevert.Click += async (_, _) => await RunRevertAsync();

            _btnCopyAll = new DarkActionButton(ActionButtonStyle.SecondaryDark) { Text = "COPY ALL" };
            _btnCopyAll.Click += (_, _) => CopyFullReportToClipboard();

            _btnRefresh = new DarkActionButton(ActionButtonStyle.OutlineCyan) { Text = "REFRESH" };
            _btnRefresh.Click += async (_, _) => await RunScanAsync(preserveFeedback: false);

            _headerPanel = new HeaderPanel(_btnApply, _btnRevert, _btnCopyAll, _btnRefresh)
            {
                Dock = DockStyle.Top
            };

            InitializeDeepCleanPanel();

            _jumpBar = new CategoryJumpBar(HardwareIdentitySnapshot.OrderedSectionNames)
            {
                Dock = DockStyle.Top
            };
            _jumpBar.SectionJumpRequested += (_, sectionIdx) => OnJumpToSection(sectionIdx);
            _jumpBar.FilterToggled += (_, changedOnly) => OnFilterToggled(changedOnly);

            _footerBar = new FooterBar
            {
                Dock = DockStyle.Bottom
            };
            _footerBar.LogClicked += (_, _) => OpenLogInNotepad();

            _scrollContainer = new SmoothCardContainer
            {
                Dock = DockStyle.Fill,
                BackColor = BgWindow
            };

            _cards = new SectionCardControl[HardwareIdentitySnapshot.OrderedSectionNames.Length];
            for (int i = 0; i < HardwareIdentitySnapshot.OrderedSectionNames.Length; i++)
            {
                string sectionName = HardwareIdentitySnapshot.OrderedSectionNames[i];
                var card = new SectionCardControl(sectionName, GetCategoryTheme(sectionName));
                card.RowCopied += (_, row) => OnRowCopied(row);
                _cards[i] = card;
            }
            _scrollContainer.SetCards(_cards);

            Controls.Add(_scrollContainer);
            Controls.Add(_jumpBar);
            Controls.Add(_deepCleanPanel);
            Controls.Add(_headerPanel);
            Controls.Add(_footerBar);

            UpdateActionButtonsState();

            _wheelFilter = new WheelScrollFilter(this, _scrollContainer);
            Application.AddMessageFilter(_wheelFilter);

            Shown += (_, _) => BeginInvoke(new Action(() => _ = RunScanAsync(preserveFeedback: false)));
        }

        private void InitializeDeepCleanPanel()
        {
            _deepCleanPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 96,
                BackColor = BgCard,
                Padding = new Padding(16, 12, 16, 12)
            };

            var lblTier = new Label
            {
                Text = "Tier:",
                ForeColor = TextLabel,
                Font = _formFont,
                AutoSize = true,
                Location = new Point(16, 16)
            };

            _cmbCleanTier = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = _formFont,
                Width = 140,
                Location = new Point(70, 12)
            };
            _cmbCleanTier.Items.AddRange(new object[] { "Standard", "Aggressive", "Nuclear" });
            _cmbCleanTier.SelectedIndex = 0;

            var lblGameDir = new Label
            {
                Text = "Game Dir:",
                ForeColor = TextLabel,
                Font = _formFont,
                AutoSize = true,
                Location = new Point(230, 16)
            };

            _txtGameDir = new TextBox
            {
                Font = _formFont,
                Width = 360,
                Location = new Point(310, 12),
                BackColor = BgWindow,
                ForeColor = TextPrimary,
                BorderStyle = BorderStyle.FixedSingle,
                ReadOnly = true
            };
            string savedGameDir = BackupStore.LoadGameDirectory();
            if (!string.IsNullOrEmpty(savedGameDir))
            {
                _txtGameDir.Text = savedGameDir;
            }

            _btnBrowseGameDir = new DarkActionButton(ActionButtonStyle.SecondaryDark)
            {
                Text = "BROWSE",
                Font = _formFont,
                Size = new Size(80, 28),
                Location = new Point(680, 10)
            };
            _btnBrowseGameDir.Click += (_, _) => BrowseGameDirectory();

            _btnDeepClean = new DarkActionButton(ActionButtonStyle.OutlineCyan)
            {
                Text = "DEEP CLEAN",
                Font = _formFont,
                Size = new Size(110, 28),
                Location = new Point(775, 10)
            };
            _btnDeepClean.Click += async (_, _) => await RunDeepCleanAsync();

            _txtDeepCleanResults = new TextBox
            {
                Font = new Font("Consolas", 8.5f, FontStyle.Regular, GraphicsUnit.Point),
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = BgWindow,
                ForeColor = TextMeta,
                BorderStyle = BorderStyle.FixedSingle,
                Location = new Point(16, 48),
                Size = new Size(870, 38),
                Visible = false
            };

            _deepCleanPanel.Controls.AddRange(new Control[]
            {
                lblTier, _cmbCleanTier, lblGameDir, _txtGameDir, _btnBrowseGameDir, _btnDeepClean, _txtDeepCleanResults
            });
        }

        private void BrowseGameDirectory()
        {
            using var fbd = new FolderBrowserDialog
            {
                Description = "Select game installation directory",
                UseDescriptionForTitle = true,
                ShowNewFolderButton = false
            };
            if (!string.IsNullOrEmpty(_txtGameDir.Text) && Directory.Exists(_txtGameDir.Text))
            {
                fbd.SelectedPath = _txtGameDir.Text;
            }
            if (fbd.ShowDialog(this) == DialogResult.OK)
            {
                _txtGameDir.Text = fbd.SelectedPath;
                BackupStore.SaveGameDirectory(fbd.SelectedPath);
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            _headerPanel.UpdateMetrics(DeviceDpi);
            _jumpBar.UpdateMetrics(DeviceDpi);
            _footerBar.UpdateMetrics(DeviceDpi);
            _scrollContainer.RelayoutCards();
            RefreshLogLinkTarget();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _scanCts?.Cancel();
            _opCts?.Cancel();
            base.OnFormClosing(e);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            TryEnableDarkTitleBar(Handle);
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            _headerPanel.UpdateMetrics(DeviceDpi);
            _jumpBar.UpdateMetrics(DeviceDpi);
            _footerBar.UpdateMetrics(DeviceDpi);
            _scrollContainer.RelayoutCards();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Application.RemoveMessageFilter(_wheelFilter);
                _scanCts?.Cancel();
                _scanCts?.Dispose();
                _opCts?.Cancel();
                _opCts?.Dispose();
                _feedbackTimer.Stop();
                _feedbackTimer.Dispose();
            }
            base.Dispose(disposing);
            if (disposing)
            {
                _formFont.Dispose();
            }
        }

        private static bool IsAdministrator() => EngineRunner.IsAdministrator();

        private async Task RunApplyAsync()
        {
            await RunPipelineOperationAsync(isApply: true);
        }

        private async Task RunRevertAsync()
        {
            await RunPipelineOperationAsync(isApply: false);
        }

        private async Task RunPipelineOperationAsync(bool isApply)
        {
            if (_isScanning || _isOperating) return;

            if (!IsAdministrator())
            {
                _feedbackTimer.Stop();
                _customReadyText = null;
                _footerBar.SetErrorState("ERROR: Run as Administrator");
                return;
            }

            string opVerb = isApply ? "APPLY" : "REVERT";
            string actionVerb = isApply ? "APPLYING" : "REVERTING";
            string firstSection = isApply ? "DISKS" : "MONITOR";

            _isOperating = true;
            _customReadyText = null;
            _feedbackTimer.Stop();
            UpdateActionButtonsState();

            foreach (SectionCardControl card in _cards)
            {
                card.ClearStageStatus();
            }

            _footerBar.SetBusyState($"STAGE 1/{SequentialApplyPipeline.TotalStages} · {actionVerb} {firstSection}...");
            RefreshLogLinkTarget();

            _opCts?.Dispose();
            _opCts = new CancellationTokenSource();
            CancellationToken ct = _opCts.Token;

            var progress = new Progress<StageProgressUpdate>(update => HandleStageProgress(update, isApply));

            Func<StageProgressUpdate, Task> onStageCompletedAsync = async update =>
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    HardwareIdentitySection refreshed = await HardwareIdentityScanner
                        .CaptureSectionAsync(update.SectionName, ct)
                        .ConfigureAwait(false);
                    await InvokeOnUiAsync(() => ApplySingleSectionRefresh(refreshed), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception scanEx)
                {
                    AppendLastRunLog(new[]
                    {
                        $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [UI-Refresh] Live capture failed for '{update.SectionName}': {scanEx}"
                    });
                }
            };

            try
            {
                int tierIndex = Math.Max(0, _cmbCleanTier.SelectedIndex);
            CleanTier cleanTier = (CleanTier)(tierIndex + 1);

            PipelineRunResult result = await Task.Run(() => isApply
                ? SequentialApplyPipeline.ExecuteApplyAsync(progress, onStageCompletedAsync, ct, cleanTier)
                : SequentialApplyPipeline.ExecuteRevertAsync(progress, onStageCompletedAsync, ct), ct);

                if (IsDisposed || Disposing) return;

                if (!string.IsNullOrWhiteSpace(result?.LogPath) && File.Exists(result.LogPath))
                {
                    _logPath = result.LogPath;
                    _footerBar.SetLogTarget(_logPath);
                }
                else
                {
                    RefreshLogLinkTarget();
                }

                var (totalValues, sectionCount, changedCount) = ComputeSnapshotMetrics();
                if (result != null && result.PostCleanReport != null && !result.PostCleanReport.Succeeded)
                {
                    _footerBar.SetErrorState($"DEEP CLEAN FAILED ({result.PostCleanReport.Failed} FAILURES) · GAME LAUNCH BLOCKED");
                    _customReadyText = $"APPLY COMPLETE BUT DEEP CLEAN FAILED · {result.PostCleanReport.Failed} FAILURES";
                }
                else if (result != null && result.Succeeded)
                {
                    _customReadyText = $"{opVerb} COMPLETE · {changedCount} CHANGED · {totalValues} VALUES · {sectionCount} SECTIONS";
                    _footerBar.SetReadyState(totalValues, sectionCount, _currentSnapshot?.Diagnostics, _customReadyText);

                    if (isApply && result.PostCleanReport != null)
                    {
                        _customReadyText = $"APPLY COMPLETE · DEEP CLEAN OK ({result.PostCleanReport.Touched} TOUCHED)";
                    }
                }
                else
                {
                    int failedCount = result?.StageResults?.Count(s => s.State == StageState.Failed) ?? 1;
                    _footerBar.SetErrorState($"ERROR: {opVerb} FAILED ({failedCount} STAGE{(failedCount == 1 ? string.Empty : "S")}) · SEE LOG");
                }
            }
            catch (OperationCanceledException)
            {
                // Ignore cancellation on form teardown
            }
            catch (Exception ex)
            {
                try
                {
                    string logPath = AppendLastRunLog(new[]
                    {
                        $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [UI-ERROR] {opVerb} unhandled exception:",
                        ex.ToString()
                    });
                    if (!IsDisposed && !Disposing)
                    {
                        _logPath = logPath;
                        _footerBar.SetLogTarget(_logPath);
                    }
                }
                catch
                {
                    // Still surface the UI footer error below if log file write failed
                }

                if (!IsDisposed && !Disposing)
                {
                    foreach (SectionCardControl card in _cards)
                    {
                        if (card.CurrentStageState == StageState.Running)
                        {
                            card.SetStageStatus(StageState.Failed, "FAILED", ex.Message);
                        }
                    }

                    _footerBar.SetErrorState($"ERROR: {TruncateSingleLine(ex.Message, 96)}");
                }
            }
            finally
            {
                if (!IsDisposed && !Disposing)
                {
                    _isOperating = false;
                    UpdateActionButtonsState();
                }
            }
        }

        private async Task RunDeepCleanAsync()
        {
            if (_isScanning || _isOperating || _isDeepCleaning) return;

            if (!EngineRunner.IsAdministrator())
            {
                _feedbackTimer.Stop();
                _customReadyText = null;
                _footerBar.SetErrorState("ERROR: Run as Administrator");
                return;
            }

            string gameDir = _txtGameDir.Text;
            if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
            {
                _footerBar.SetErrorState("ERROR: Select a valid game directory first");
                return;
            }

            CleanTier tier = (CleanTier)_cmbCleanTier.SelectedIndex + 1;
            bool quarantine = false;

            _isDeepCleaning = true;
            _customReadyText = null;
            _feedbackTimer.Stop();
            UpdateActionButtonsState();
            _txtDeepCleanResults.Visible = true;
            _txtDeepCleanResults.Text = "[DeepClean] Starting...";
            _footerBar.SetBusyState($"DEEP CLEAN ({tier})...");

            _deepCleanCts?.Dispose();
            _deepCleanCts = new CancellationTokenSource();
            CancellationToken ct = _deepCleanCts.Token;

            try
            {
                string outDir = BackupStore.ResolveOutDirectory();
                var deepClean = new DeepCleanEngine(gameDir, outDir, quarantine, msg =>
                {
                    if (!IsDisposed && !Disposing)
                    {
                        BeginInvoke(new Action(() =>
                        {
                            _txtDeepCleanResults.AppendText(Environment.NewLine + msg);
                        }));
                    }
                });

                CleanReport report = await Task.Run(() => deepClean.Run(tier, stopProcesses: true, ct), ct);

                if (IsDisposed || Disposing) return;

                string formatted = DeepCleanEngine.FormatReport(report);
                _txtDeepCleanResults.Text = formatted;

                if (report.Succeeded)
                {
                    _customReadyText = $"DEEP CLEAN COMPLETE · {report.Touched} TOUCHED · {report.Items.Count} ITEMS";
                    _footerBar.SetReadyState(0, 0, null, _customReadyText);
                }
                else
                {
                    _footerBar.SetErrorState($"DEEP CLEAN FAILED ({report.Failed} FAILURES)");
                }
            }
            catch (OperationCanceledException)
            {
                // Ignored
            }
            catch (Exception ex)
            {
                try
                {
                    AppendLastRunLog(new[]
                    {
                        $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [DeepClean] Unhandled exception:",
                        ex.ToString()
                    });
                }
                catch { }

                if (!IsDisposed && !Disposing)
                {
                    _txtDeepCleanResults.AppendText(Environment.NewLine + $"[ERROR] {ex.Message}");
                    _footerBar.SetErrorState($"DEEP CLEAN ERROR · {TruncateSingleLine(ex.Message, 96)}");
                }
            }
            finally
            {
                if (!IsDisposed && !Disposing)
                {
                    _isDeepCleaning = false;
                    UpdateActionButtonsState();
                }
            }
        }

        private void HandleStageProgress(StageProgressUpdate update, bool isApply)
        {
            if (IsDisposed || Disposing || update == null) return;

            SectionCardControl card = FindCardBySection(update.SectionName);
            if (update.State == StageState.Running)
            {
                string runningBadge = isApply ? "APPLYING..." : "REVERTING...";
                string actionVerb = isApply ? "APPLYING" : "REVERTING";
                card?.SetStageStatus(StageState.Running, runningBadge, update.DetailMessage);
                _footerBar.SetBusyState($"STAGE {update.StageIndex}/{update.TotalStages} · {actionVerb} {update.SectionName.ToUpperInvariant()}...");
                RefreshLogLinkTarget();
                return;
            }

            card?.SetStageStatus(update.State, update.BadgeText, update.DetailMessage);
        }

        private SectionCardControl FindCardBySection(string sectionName)
        {
            for (int i = 0; i < _cards.Length; i++)
            {
                if (string.Equals(_cards[i].SectionName, sectionName, StringComparison.OrdinalIgnoreCase))
                {
                    return _cards[i];
                }
            }
            return null;
        }

        private Task InvokeOnUiAsync(Action action, CancellationToken ct)
        {
            if (ct.IsCancellationRequested || IsDisposed || Disposing || !IsHandleCreated)
            {
                return Task.FromCanceled(ct.IsCancellationRequested ? ct : new CancellationToken(true));
            }

            if (!InvokeRequired)
            {
                action();
                return Task.CompletedTask;
            }

            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationTokenRegistration reg = ct.Register(() => tcs.TrySetCanceled(ct));

            try
            {
                BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (ct.IsCancellationRequested || IsDisposed || Disposing)
                        {
                            tcs.TrySetCanceled(ct.IsCancellationRequested ? ct : new CancellationToken(true));
                            return;
                        }

                        action();
                        tcs.TrySetResult();
                    }
                    catch (Exception ex)
                    {
                        tcs.TrySetException(ex);
                    }
                }));
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }

            tcs.Task.ContinueWith(_ => reg.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return tcs.Task;
        }

        private void ApplySingleSectionRefresh(HardwareIdentitySection refreshedSection)
        {
            if (IsDisposed || Disposing || refreshedSection == null) return;

            var updatedSections = new List<HardwareIdentitySection>(HardwareIdentitySnapshot.OrderedSectionNames.Length);
            foreach (string name in HardwareIdentitySnapshot.OrderedSectionNames)
            {
                if (string.Equals(name, refreshedSection.Name, StringComparison.OrdinalIgnoreCase))
                {
                    updatedSections.Add(refreshedSection);
                }
                else
                {
                    HardwareIdentitySection existing = _currentSnapshot?.Sections?.FirstOrDefault(s =>
                        string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
                    updatedSections.Add(existing ?? new HardwareIdentitySection(name, Array.Empty<HardwareIdentityRow>()));
                }
            }

            _currentSnapshot = new HardwareIdentitySnapshot(
                DateTime.UtcNow,
                updatedSections,
                _currentSnapshot?.Diagnostics ?? Array.Empty<string>());
            _baselineSnapshot ??= _currentSnapshot;

            Dictionary<string, string> baselineLookup = BuildLookupMap(_baselineSnapshot);
            bool hasBaseline = _baselineSnapshot != null && !ReferenceEquals(_baselineSnapshot, _currentSnapshot);

            SectionCardControl targetCard = FindCardBySection(refreshedSection.Name);
            if (targetCard != null)
            {
                var (items, _) = BuildCardRowViews(refreshedSection, baselineLookup, hasBaseline, _showChangedOnly);
                targetCard.SetRows(items);
                targetCard.Visible = !_showChangedOnly || items.Count > 0;
            }

            var (sectionCounts, totalChanged) = ComputeSectionCountsAndDiff(baselineLookup, hasBaseline);
            _scrollContainer.SetEmptyNotice(
                _showChangedOnly && totalChanged == 0
                    ? "No values differ from initial session baseline."
                    : null);
            _scrollContainer.RelayoutCards();
            targetCard?.Update();
            _jumpBar.UpdateCounts(sectionCounts, totalChanged);
        }

        private void RefreshLogLinkTarget()
        {
            string resolved = ResolveLastRunLogPath();
            if (!string.Equals(resolved, _logPath, StringComparison.OrdinalIgnoreCase))
            {
                _logPath = resolved;
                _footerBar.SetLogTarget(_logPath);
            }
        }

        private static string TruncateSingleLine(string text, int maxLength)
        {
            if (string.IsNullOrWhiteSpace(text)) return "Unexpected error";
            string clean = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
            return clean.Length <= maxLength ? clean : clean.Substring(0, maxLength - 3) + "...";
        }

        private async Task RunScanAsync(bool preserveFeedback)
        {
            if (_isScanning || _isOperating) return;

            _isScanning = true;
            _customReadyText = null;
            if (!preserveFeedback)
            {
                _feedbackTimer.Stop();
            }
            foreach (SectionCardControl card in _cards)
            {
                card.ClearStageStatus();
            }
            UpdateActionButtonsState();
            _footerBar.SetBusyState("SCANNING...");

            _scanCts?.Dispose();
            _scanCts = new CancellationTokenSource();
            CancellationToken ct = _scanCts.Token;

            bool exitedScanning = false;
            try
            {
                Task<HardwareIdentitySnapshot> scanTask = Task.Run(() => HardwareIdentityScanner.CaptureAsync(ct), ct);
                Task<string> logTask = Task.Run(ResolveLastRunLogPath, ct);

                await Task.WhenAll(scanTask, logTask);
                if (IsDisposed || Disposing) return;

                HardwareIdentitySnapshot next = await scanTask;
                string resolvedLog = await logTask;

                _baselineSnapshot ??= next;
                _currentSnapshot = next;
                _logPath = resolvedLog;
                _footerBar.SetLogTarget(_logPath);

                RenderSnapshot();
                RestoreFooterReadyState();
            }
            catch (OperationCanceledException)
            {
                // Ignore cancellation on teardown
                exitedScanning = true;
            }
            catch (Exception ex)
            {
                try
                {
                    AppendLastRunLog(new[]
                    {
                        $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [UI-Scan] Scanning failed:",
                        ex.ToString()
                    });
                }
                catch
                {
                    // Ignore log write failures
                }
                if (!IsDisposed && !Disposing)
                {
                    _footerBar.SetErrorState($"SCAN FAILED · {TruncateSingleLine(ex.Message, 96)}");
                }
                exitedScanning = true;
            }
            finally
            {
                if (!exitedScanning)
                {
                    if (!IsDisposed && !Disposing)
                    {
                        _isScanning = false;
                        UpdateActionButtonsState();
                    }
                }
            }
        }

        private void OnJumpToSection(int sectionIndex)
        {
            if (sectionIndex < 0 || sectionIndex >= _cards.Length) return;

            if (_showChangedOnly && !_cards[sectionIndex].Visible)
            {
                _showChangedOnly = false;
                _jumpBar.SetFilterMode(false);
                RenderSnapshot();
            }

            _scrollContainer.SmoothScrollToCard(sectionIndex);
        }

        private void OnFilterToggled(bool changedOnly)
        {
            if (_showChangedOnly == changedOnly) return;
            _showChangedOnly = changedOnly;
            _jumpBar.SetFilterMode(_showChangedOnly);
            RenderSnapshot();
        }

        private void RenderSnapshot()
        {
            if (_currentSnapshot == null) return;

            Dictionary<string, string> baselineLookup = BuildLookupMap(_baselineSnapshot);
            bool hasBaseline = _baselineSnapshot != null && !ReferenceEquals(_baselineSnapshot, _currentSnapshot);

            var sectionCounts = new int[_cards.Length];
            int totalChanged = 0;

            _scrollContainer.SuspendLayout();
            try
            {
                for (int i = 0; i < _cards.Length; i++)
                {
                    SectionCardControl card = _cards[i];
                    HardwareIdentitySection section = _currentSnapshot.Sections.FirstOrDefault(s =>
                        string.Equals(s.Name, card.SectionName, StringComparison.OrdinalIgnoreCase));

                    if (section == null)
                    {
                        sectionCounts[i] = 0;
                        card.SetRows(Array.Empty<CardRowView>());
                        card.Visible = !_showChangedOnly;
                        continue;
                    }

                    sectionCounts[i] = section.Rows.Count;
                    var (items, changedInCard) = BuildCardRowViews(section, baselineLookup, hasBaseline, _showChangedOnly);
                    totalChanged += changedInCard;

                    card.SetRows(items);
                    card.Visible = !_showChangedOnly || items.Count > 0;
                }

                _scrollContainer.SetEmptyNotice(
                    _showChangedOnly && totalChanged == 0
                        ? "No values differ from initial session baseline."
                        : null);
                _scrollContainer.RelayoutCards();
            }
            finally
            {
                _scrollContainer.ResumeLayout(performLayout: true);
            }

            _jumpBar.UpdateCounts(sectionCounts, totalChanged);
        }

        private static (List<CardRowView> Items, int ChangedCount) BuildCardRowViews(
            HardwareIdentitySection section,
            Dictionary<string, string> baselineLookup,
            bool hasBaseline,
            bool showChangedOnly)
        {
            var labelCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var items = new List<CardRowView>(section.Rows.Count);
            int changedCount = 0;

            foreach (HardwareIdentityRow row in section.Rows)
            {
                labelCounts.TryGetValue(row.Label ?? string.Empty, out int occurrence);
                labelCounts[row.Label ?? string.Empty] = occurrence + 1;

                bool isChanged = false;
                string baselineValue = null;
                if (hasBaseline)
                {
                    string key = MakeRowKey(section.Name, row.Label, occurrence);
                    if (baselineLookup.TryGetValue(key, out string baseVal))
                    {
                        baselineValue = baseVal;
                        isChanged = !string.Equals(baseVal ?? string.Empty, row.Value ?? string.Empty, StringComparison.Ordinal);
                    }
                    else
                    {
                        baselineValue = "(new)";
                        isChanged = true;
                    }
                }

                if (isChanged) changedCount++;
                if (showChangedOnly && !isChanged) continue;

                bool isPlaceholder = string.Equals(row.Value, "(none)", StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(row.Value, "(unavailable)", StringComparison.OrdinalIgnoreCase) ||
                                     string.IsNullOrWhiteSpace(row.Value);

                items.Add(new CardRowView(row, isChanged, baselineValue, isPlaceholder));
            }

            return (items, changedCount);
        }

        private (int[] SectionCounts, int TotalChanged) ComputeSectionCountsAndDiff(
            Dictionary<string, string> baselineLookup,
            bool hasBaseline)
        {
            var sectionCounts = new int[_cards.Length];
            int totalChanged = 0;
            if (_currentSnapshot == null) return (sectionCounts, 0);

            for (int i = 0; i < _cards.Length; i++)
            {
                HardwareIdentitySection section = _currentSnapshot.Sections.FirstOrDefault(s =>
                    string.Equals(s.Name, _cards[i].SectionName, StringComparison.OrdinalIgnoreCase));
                if (section == null) continue;

                sectionCounts[i] = section.Rows.Count;
                if (!hasBaseline) continue;

                var labelCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (HardwareIdentityRow row in section.Rows)
                {
                    labelCounts.TryGetValue(row.Label ?? string.Empty, out int occurrence);
                    labelCounts[row.Label ?? string.Empty] = occurrence + 1;
                    string key = MakeRowKey(section.Name, row.Label, occurrence);
                    if (!baselineLookup.TryGetValue(key, out string baseVal) ||
                        !string.Equals(baseVal ?? string.Empty, row.Value ?? string.Empty, StringComparison.Ordinal))
                    {
                        totalChanged++;
                    }
                }
            }

            return (sectionCounts, totalChanged);
        }

        private (int TotalValues, int SectionCount, int ChangedCount) ComputeSnapshotMetrics()
        {
            if (_currentSnapshot == null) return (0, 0, 0);
            Dictionary<string, string> baselineLookup = BuildLookupMap(_baselineSnapshot);
            bool hasBaseline = _baselineSnapshot != null && !ReferenceEquals(_baselineSnapshot, _currentSnapshot);
            var (_, totalChanged) = ComputeSectionCountsAndDiff(baselineLookup, hasBaseline);
            return (_currentSnapshot.TotalValueCount, _currentSnapshot.Sections.Count, totalChanged);
        }

        private static Dictionary<string, string> BuildLookupMap(HardwareIdentitySnapshot snapshot)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (snapshot == null) return map;

            foreach (HardwareIdentitySection section in snapshot.Sections)
            {
                var labelCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (HardwareIdentityRow row in section.Rows)
                {
                    labelCounts.TryGetValue(row.Label ?? string.Empty, out int occurrence);
                    labelCounts[row.Label ?? string.Empty] = occurrence + 1;
                    map[MakeRowKey(section.Name, row.Label, occurrence)] = row.Value ?? string.Empty;
                }
            }

            return map;
        }

        private static string MakeRowKey(string sectionName, string label, int occurrence)
        {
            return $"{sectionName}|{label}|{occurrence}";
        }

        private void CopyFullReportToClipboard()
        {
            if (_currentSnapshot == null) return;

            string report = _currentSnapshot.FormatFixedWidthReport();
            if (TrySetClipboardText(report))
            {
                ShowTransientFeedback("COPIED: FULL 6-SECTION REPORT");
            }
            else
            {
                ShowTransientFeedback("CLIPBOARD BUSY · COPY FAILED");
            }
        }

        private void OnRowCopied(HardwareIdentityRow row)
        {
            if (row == null) return;

            if (string.IsNullOrEmpty(row.Value))
            {
                ShowTransientFeedback($"EMPTY VALUE: {row.Label}");
                return;
            }

            if (TrySetClipboardText(row.Value))
            {
                ShowTransientFeedback($"COPIED: {row.Label}");
            }
            else
            {
                ShowTransientFeedback("CLIPBOARD BUSY · COPY FAILED");
            }
        }

        private static bool TrySetClipboardText(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void ShowTransientFeedback(string message)
        {
            _feedbackTimer.Stop();
            _footerBar.SetFeedbackState(message);
            _feedbackTimer.Start();
        }

        private void RestoreFooterReadyState()
        {
            if (_isOperating)
            {
                return;
            }

            if (_isScanning || _currentSnapshot == null)
            {
                _footerBar.SetBusyState("SCANNING...");
                return;
            }

            _footerBar.SetReadyState(
                _currentSnapshot.TotalValueCount,
                _currentSnapshot.Sections.Count,
                _currentSnapshot.Diagnostics,
                _customReadyText);
        }

        private void UpdateActionButtonsState()
        {
            bool idle = !_isScanning && !_isOperating && !_isDeepCleaning;
            _btnApply.Enabled = idle;
            _btnRevert.Enabled = idle;
            _btnRefresh.Enabled = idle;
            _btnCopyAll.Enabled = idle && _currentSnapshot != null;
            _btnDeepClean.Enabled = idle;
            _cmbCleanTier.Enabled = idle;
            _btnBrowseGameDir.Enabled = idle;
        }

        private static string GetLastRunLogPath()
        {
            return Path.Combine(BackupStore.ResolveOutDirectory(), "last_run.log");
        }

        private static string ResolveLastRunLogPath()
        {
            try
            {
                string path = GetLastRunLogPath();
                return File.Exists(path) ? path : null;
            }
            catch
            {
                return null;
            }
        }

        private static string AppendLastRunLog(IEnumerable<string> lines)
        {
            string logPath = GetLastRunLogPath();
            string dir = Path.GetDirectoryName(logPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var sb = new StringBuilder();
            foreach (string line in lines)
            {
                sb.AppendLine(line);
            }
            sb.AppendLine();
            File.AppendAllText(logPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return logPath;
        }

        private void OpenLogInNotepad()
        {
            if (string.IsNullOrWhiteSpace(_logPath) || !File.Exists(_logPath))
            {
                _logPath = ResolveLastRunLogPath();
                _footerBar.SetLogTarget(_logPath);
                if (string.IsNullOrWhiteSpace(_logPath))
                {
                    ShowTransientFeedback("NO OUT\\LAST_RUN.LOG YET");
                    return;
                }
            }

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "notepad.exe",
                    Arguments = $"\"{_logPath}\"",
                    UseShellExecute = true
                };
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                ShowTransientFeedback($"UNABLE TO OPEN LOG · {ex.Message}");
            }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

        private static void TryEnableDarkTitleBar(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return;
            try
            {
                const int DwmwaUseImmersiveDarkMode = 20;
                int enabled = 1;
                DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref enabled, sizeof(int));
            }
            catch
            {
                // Ignored on older Windows builds
            }
        }

        #region Shared Helpers & Custom Controls

        private enum ActionButtonStyle
        {
            PrimaryCyan,
            SecondaryDark,
            OutlineCyan
        }

        private sealed record CardRowView(
            HardwareIdentityRow Row,
            bool IsChanged,
            string BaselineValue,
            bool IsPlaceholder);

        private static StringFormat CreateStringFormat(StringAlignment horizontalAlignment)
        {
            return new StringFormat(StringFormatFlags.NoWrap)
            {
                Alignment = horizontalAlignment,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter,
                HotkeyPrefix = HotkeyPrefix.None
            };
        }

        private sealed class HeaderPanel : Panel
        {
            private readonly DarkActionButton _applyBtn;
            private readonly DarkActionButton _revertBtn;
            private readonly DarkActionButton _copyAllBtn;
            private readonly DarkActionButton _refreshBtn;
            private readonly Font _titleFont;
            private readonly Font _subtitleFont;
            private readonly SolidBrush _bgWindowBrush;
            private readonly SolidBrush _whiteBrush;
            private readonly SolidBrush _subtitleBrush;
            private readonly SolidBrush _iconBgBrush;
            private readonly Pen _iconBorderPen;
            private readonly Pen _iconGlyphPen;
            private readonly Pen _dividerPen;
            private readonly StringFormat _leftFormat;
            private GraphicsPath _iconPath;
            private RectangleF _iconRect;
            private float _lastScale = -1f;

            public HeaderPanel(
                DarkActionButton applyBtn,
                DarkActionButton revertBtn,
                DarkActionButton copyAllBtn,
                DarkActionButton refreshBtn)
            {
                _applyBtn = applyBtn;
                _revertBtn = revertBtn;
                _copyAllBtn = copyAllBtn;
                _refreshBtn = refreshBtn;

                SetStyle(
                    ControlStyles.UserPaint |
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.ResizeRedraw,
                    true);

                BackColor = BgWindow;
                _titleFont = new Font("Segoe UI Semibold", 18.0f, FontStyle.Bold, GraphicsUnit.Point);
                _subtitleFont = new Font("Segoe UI", 9.25f, FontStyle.Regular, GraphicsUnit.Point);
                _bgWindowBrush = new SolidBrush(BgWindow);
                _whiteBrush = new SolidBrush(TextWhite);
                _subtitleBrush = new SolidBrush(TextSubtitle);
                _iconBgBrush = new SolidBrush(Color.FromArgb(14, 41, 58));
                _iconBorderPen = new Pen(Color.FromArgb(72, AccentCyan.R, AccentCyan.G, AccentCyan.B), 1f);
                _iconGlyphPen = new Pen(AccentCyan, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                _dividerPen = new Pen(DividerRow, 1f);
                _leftFormat = CreateStringFormat(StringAlignment.Near);

                Controls.AddRange(new Control[] { _applyBtn, _revertBtn, _copyAllBtn, _refreshBtn });
                UpdateMetrics(96);
            }

            public void UpdateMetrics(int dpi)
            {
                float scale = Math.Max(1f, dpi / 96f);
                Height = (int)Math.Round(78 * scale);

                int btnH = (int)Math.Round(32 * scale);
                _applyBtn.Size = new Size((int)Math.Round(84 * scale), btnH);
                _revertBtn.Size = new Size((int)Math.Round(88 * scale), btnH);
                _copyAllBtn.Size = new Size((int)Math.Round(96 * scale), btnH);
                _refreshBtn.Size = new Size((int)Math.Round(92 * scale), btnH);

                if (Math.Abs(scale - _lastScale) > 0.01f || _iconPath == null)
                {
                    _lastScale = scale;
                    _iconPath?.Dispose();
                    float iconSize = 30f * scale;
                    float iconY = (Height - iconSize) / 2f;
                    _iconRect = new RectangleF(24f * scale, iconY, iconSize, iconSize);
                    _iconPath = CreateRoundedRectPath(_iconRect, 8f * scale);
                    _iconGlyphPen.Width = 1.5f * scale;
                }

                PositionButtons();
                Invalidate();
            }

            protected override void OnResize(EventArgs eventargs)
            {
                base.OnResize(eventargs);
                PositionButtons();
            }

            private void PositionButtons()
            {
                float scale = Math.Max(1f, DeviceDpi / 96f);
                int padRight = (int)Math.Round(24 * scale);
                int gap = (int)Math.Round(8 * scale);
                int y = (Height - _applyBtn.Height) / 2;

                _refreshBtn.Location = new Point(ClientSize.Width - padRight - _refreshBtn.Width, y);
                _copyAllBtn.Location = new Point(_refreshBtn.Left - gap - _copyAllBtn.Width, y);
                _revertBtn.Location = new Point(_copyAllBtn.Left - gap - _revertBtn.Width, y);
                _applyBtn.Location = new Point(_revertBtn.Left - gap - _applyBtn.Width, y);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.FillRectangle(_bgWindowBrush, e.ClipRectangle);
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                g.SmoothingMode = SmoothingMode.AntiAlias;

                float scale = Math.Max(1f, DeviceDpi / 96f);
                if (_iconPath != null)
                {
                    g.FillPath(_iconBgBrush, _iconPath);
                    g.DrawPath(_iconBorderPen, _iconPath);
                }

                // Clean geometric shield/chip glyph
                float cx = _iconRect.X + (_iconRect.Width / 2f);
                float cy = _iconRect.Y + (_iconRect.Height / 2f);
                float r = 6f * scale;
                g.DrawRectangle(_iconGlyphPen, cx - r, cy - r, r * 2f, r * 2f);
                g.DrawRectangle(_iconGlyphPen, cx - (2.4f * scale), cy - (2.4f * scale), 4.8f * scale, 4.8f * scale);

                float textLeft = _iconRect.Right + (14f * scale);
                float rightLimit = Math.Max(textLeft + 100f, _applyBtn.Left - (16f * scale));
                float availW = rightLimit - textLeft;

                float titleY = 12f * scale;
                g.DrawString(
                    "Hardware identity",
                    _titleFont,
                    _whiteBrush,
                    new RectangleF(textLeft, titleY, availW, 31f * scale),
                    _leftFormat);

                g.DrawString(
                    "The values below are what the OS, drivers and anti-cheats currently see.",
                    _subtitleFont,
                    _subtitleBrush,
                    new RectangleF(textLeft, titleY + (31f * scale), availW, 20f * scale),
                    _leftFormat);

                g.SmoothingMode = SmoothingMode.Default;
                g.DrawLine(_dividerPen, 0, Height - 1, Width, Height - 1);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _iconPath?.Dispose();
                    _titleFont.Dispose();
                    _subtitleFont.Dispose();
                    _bgWindowBrush.Dispose();
                    _whiteBrush.Dispose();
                    _subtitleBrush.Dispose();
                    _iconBgBrush.Dispose();
                    _iconBorderPen.Dispose();
                    _iconGlyphPen.Dispose();
                    _dividerPen.Dispose();
                    _leftFormat.Dispose();
                }
                base.Dispose(disposing);
            }
        }

        private sealed class CategoryJumpBar : Panel
        {
            private readonly string[] _sectionNames;
            private readonly int[] _counts;
            private readonly RectangleF[] _pillRects;
            private readonly GraphicsPath[] _pillPaths;
            private readonly SolidBrush[] _pillBgBrushes;
            private readonly SolidBrush[] _pillHoverBrushes;
            private readonly SolidBrush[] _accentBrushes;
            private readonly Pen[] _pillBorderPens;

            private readonly Font _pillFont;
            private readonly Font _toggleFont;
            private readonly SolidBrush _bgBrush;
            private readonly SolidBrush _toggleBgBrush;
            private readonly SolidBrush _toggleActiveBrush;
            private readonly SolidBrush _textPrimaryBrush;
            private readonly SolidBrush _textLabelBrush;
            private readonly SolidBrush _textDarkBrush;
            private readonly SolidBrush _emeraldBrush;
            private readonly Pen _dividerPen;
            private readonly Pen _toggleBorderPen;
            private readonly StringFormat _centerFormat;

            private RectangleF _toggleContainerRect;
            private RectangleF _allRect;
            private RectangleF _changedRect;
            private GraphicsPath _toggleBgPath;
            private GraphicsPath _allPath;
            private GraphicsPath _changedPath;

            private int _hoveredPill = -1;
            private int _hoveredToggle = -1; // 0 = ALL, 1 = CHANGED
            private bool _changedOnly;
            private int _changedCount;
            private bool _geometryDirty = true;

            public event EventHandler<int> SectionJumpRequested;
            public event EventHandler<bool> FilterToggled;

            public CategoryJumpBar(string[] sectionNames)
            {
                _sectionNames = sectionNames ?? Array.Empty<string>();
                int n = _sectionNames.Length;
                _counts = new int[n];
                _pillRects = new RectangleF[n];
                _pillPaths = new GraphicsPath[n];
                _pillBgBrushes = new SolidBrush[n];
                _pillHoverBrushes = new SolidBrush[n];
                _accentBrushes = new SolidBrush[n];
                _pillBorderPens = new Pen[n];

                for (int i = 0; i < n; i++)
                {
                    CategoryTheme theme = GetCategoryTheme(_sectionNames[i]);
                    _pillBgBrushes[i] = new SolidBrush(theme.BadgeBg);
                    _pillHoverBrushes[i] = new SolidBrush(Color.FromArgb(46, theme.Accent.R, theme.Accent.G, theme.Accent.B));
                    _accentBrushes[i] = new SolidBrush(theme.Accent);
                    _pillBorderPens[i] = new Pen(Color.FromArgb(72, theme.Accent.R, theme.Accent.G, theme.Accent.B), 1f);
                }

                SetStyle(
                    ControlStyles.UserPaint |
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.ResizeRedraw,
                    true);
                DoubleBuffered = true;
                BackColor = BgWindow;

                _pillFont = new Font("Segoe UI Semibold", 8.25f, FontStyle.Bold, GraphicsUnit.Point);
                _toggleFont = new Font("Segoe UI Semibold", 8.0f, FontStyle.Bold, GraphicsUnit.Point);

                _bgBrush = new SolidBrush(BgWindow);
                _toggleBgBrush = new SolidBrush(BtnSecondaryBg);
                _toggleActiveBrush = new SolidBrush(AccentCyan);
                _textPrimaryBrush = new SolidBrush(TextPrimary);
                _textLabelBrush = new SolidBrush(TextLabel);
                _textDarkBrush = new SolidBrush(BgWindow);
                _emeraldBrush = new SolidBrush(ChangedDotEmerald);
                _dividerPen = new Pen(DividerRow, 1f);
                _toggleBorderPen = new Pen(BtnSecondaryBorder, 1f);
                _centerFormat = CreateStringFormat(StringAlignment.Center);

                UpdateMetrics(96);
            }

            public void UpdateMetrics(int dpi)
            {
                float scale = Math.Max(1f, dpi / 96f);
                Height = (int)Math.Round(36 * scale);
                _geometryDirty = true;
                Invalidate();
            }

            public void UpdateCounts(int[] counts, int changedCount)
            {
                if (counts != null)
                {
                    int len = Math.Min(_counts.Length, counts.Length);
                    Array.Copy(counts, _counts, len);
                }
                _changedCount = changedCount;
                _geometryDirty = true;
                Invalidate();
            }

            public void SetFilterMode(bool changedOnly)
            {
                if (_changedOnly != changedOnly)
                {
                    _changedOnly = changedOnly;
                    Invalidate();
                }
            }

            protected override void OnSizeChanged(EventArgs e)
            {
                base.OnSizeChanged(e);
                _geometryDirty = true;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                EnsureLayout();

                int nextPill = -1;
                for (int i = 0; i < _pillRects.Length; i++)
                {
                    if (_pillRects[i].Contains(e.Location))
                    {
                        nextPill = i;
                        break;
                    }
                }

                int nextToggle = -1;
                if (nextPill < 0)
                {
                    if (_allRect.Contains(e.Location)) nextToggle = 0;
                    else if (_changedRect.Contains(e.Location)) nextToggle = 1;
                }

                if (nextPill != _hoveredPill || nextToggle != _hoveredToggle)
                {
                    _hoveredPill = nextPill;
                    _hoveredToggle = nextToggle;
                    Cursor = (nextPill >= 0 || nextToggle >= 0) ? Cursors.Hand : Cursors.Default;
                    Invalidate();
                }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                if (_hoveredPill != -1 || _hoveredToggle != -1)
                {
                    _hoveredPill = -1;
                    _hoveredToggle = -1;
                    Cursor = Cursors.Default;
                    Invalidate();
                }
            }

            protected override void OnMouseClick(MouseEventArgs e)
            {
                base.OnMouseClick(e);
                if (e.Button != MouseButtons.Left) return;
                EnsureLayout();

                for (int i = 0; i < _pillRects.Length; i++)
                {
                    if (_pillRects[i].Contains(e.Location))
                    {
                        SectionJumpRequested?.Invoke(this, i);
                        return;
                    }
                }

                if (_allRect.Contains(e.Location))
                {
                    FilterToggled?.Invoke(this, false);
                }
                else if (_changedRect.Contains(e.Location))
                {
                    FilterToggled?.Invoke(this, true);
                }
            }

            private void EnsureLayout()
            {
                if (!_geometryDirty || Width <= 0 || Height <= 0) return;
                _geometryDirty = false;

                float scale = Math.Max(1f, DeviceDpi / 96f);
                float padX = 24f * scale;
                float pillH = 22f * scale;
                float pillY = (Height - pillH) / 2f;
                float gap = 8f * scale;

                // Right-aligned toggle: ALL | CHANGED (or CHANGED · N)
                string changedText = _changedCount > 0 ? $"CHANGED · {_changedCount}" : "CHANGED";
                int allTextW = TextRenderer.MeasureText("ALL", _toggleFont, Size.Empty, TextFormatFlags.NoPadding).Width;
                int chgTextW = TextRenderer.MeasureText(changedText, _toggleFont, Size.Empty, TextFormatFlags.NoPadding).Width;
                float allW = Math.Max(40f * scale, allTextW + (18f * scale));
                float chgW = Math.Max(68f * scale, chgTextW + (20f * scale));
                float toggleW = allW + chgW + (4f * scale);
                float toggleH = 24f * scale;
                float toggleY = (Height - toggleH) / 2f;
                float toggleX = Math.Max(padX + 100f, Width - padX - toggleW);

                _toggleContainerRect = new RectangleF(toggleX, toggleY, toggleW, toggleH);
                _allRect = new RectangleF(toggleX + (2f * scale), toggleY + (2f * scale), allW, toggleH - (4f * scale));
                _changedRect = new RectangleF(_allRect.Right, toggleY + (2f * scale), chgW, toggleH - (4f * scale));

                _toggleBgPath?.Dispose();
                _allPath?.Dispose();
                _changedPath?.Dispose();
                _toggleBgPath = CreateRoundedRectPath(_toggleContainerRect, toggleH / 2f);
                _allPath = CreateRoundedRectPath(_allRect, (toggleH - (4f * scale)) / 2f);
                _changedPath = CreateRoundedRectPath(_changedRect, (toggleH - (4f * scale)) / 2f);

                float x = padX;
                float maxPillRight = toggleX - (12f * scale);
                for (int i = 0; i < _sectionNames.Length; i++)
                {
                    _pillPaths[i]?.Dispose();
                    string label = $"{_sectionNames[i]} · {_counts[i]}";
                    int textW = TextRenderer.MeasureText(label, _pillFont, Size.Empty, TextFormatFlags.NoPadding).Width;
                    float w = textW + (30f * scale);

                    if (x + w <= maxPillRight)
                    {
                        _pillRects[i] = new RectangleF(x, pillY, w, pillH);
                        _pillPaths[i] = CreateRoundedRectPath(_pillRects[i], pillH / 2f);
                        x += w + gap;
                    }
                    else
                    {
                        _pillRects[i] = RectangleF.Empty;
                        _pillPaths[i] = null;
                    }
                }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                EnsureLayout();
                Graphics g = e.Graphics;
                g.FillRectangle(_bgBrush, e.ClipRectangle);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                float scale = Math.Max(1f, DeviceDpi / 96f);

                for (int i = 0; i < _sectionNames.Length; i++)
                {
                    GraphicsPath path = _pillPaths[i];
                    if (path == null) continue;

                    RectangleF rect = _pillRects[i];
                    g.FillPath(i == _hoveredPill ? _pillHoverBrushes[i] : _pillBgBrushes[i], path);
                    g.DrawPath(_pillBorderPens[i], path);

                    float dotD = 5.5f * scale;
                    float dotX = rect.X + (9f * scale);
                    float dotY = rect.Y + ((rect.Height - dotD) / 2f);
                    g.FillEllipse(_accentBrushes[i], dotX, dotY, dotD, dotD);

                    string label = $"{_sectionNames[i]} · {_counts[i]}";
                    float textLeft = dotX + dotD + (3f * scale);
                    RectangleF textRect = new(textLeft, rect.Y, Math.Max(10f, rect.Right - textLeft - (5f * scale)), rect.Height);
                    g.DrawString(label, _pillFont, _accentBrushes[i], textRect, _centerFormat);
                }

                // Segmented ALL / CHANGED toggle
                if (_toggleBgPath != null)
                {
                    g.FillPath(_toggleBgBrush, _toggleBgPath);
                    g.DrawPath(_toggleBorderPen, _toggleBgPath);

                    if (!_changedOnly && _allPath != null)
                    {
                        g.FillPath(_toggleActiveBrush, _allPath);
                    }
                    else if (_changedOnly && _changedPath != null)
                    {
                        g.FillPath(_emeraldBrush, _changedPath);
                    }

                    g.DrawString(
                        "ALL",
                        _toggleFont,
                        !_changedOnly ? _textDarkBrush : (_hoveredToggle == 0 ? _textPrimaryBrush : _textLabelBrush),
                        _allRect,
                        _centerFormat);

                    string changedText = _changedCount > 0 ? $"CHANGED · {_changedCount}" : "CHANGED";
                    g.DrawString(
                        changedText,
                        _toggleFont,
                        _changedOnly ? _textDarkBrush : (_hoveredToggle == 1 ? _textPrimaryBrush : _textLabelBrush),
                        _changedRect,
                        _centerFormat);
                }

                g.SmoothingMode = SmoothingMode.Default;
                g.DrawLine(_dividerPen, 0, Height - 1, Width, Height - 1);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    for (int i = 0; i < _sectionNames.Length; i++)
                    {
                        _pillPaths[i]?.Dispose();
                        _pillBgBrushes[i].Dispose();
                        _pillHoverBrushes[i].Dispose();
                        _accentBrushes[i].Dispose();
                        _pillBorderPens[i].Dispose();
                    }
                    _toggleBgPath?.Dispose();
                    _allPath?.Dispose();
                    _changedPath?.Dispose();

                    _pillFont.Dispose();
                    _toggleFont.Dispose();
                    _bgBrush.Dispose();
                    _toggleBgBrush.Dispose();
                    _toggleActiveBrush.Dispose();
                    _textPrimaryBrush.Dispose();
                    _textLabelBrush.Dispose();
                    _textDarkBrush.Dispose();
                    _emeraldBrush.Dispose();
                    _dividerPen.Dispose();
                    _toggleBorderPen.Dispose();
                    _centerFormat.Dispose();
                }
                base.Dispose(disposing);
            }
        }

        private sealed class DarkActionButton : Control
        {
            private readonly ActionButtonStyle _style;
            private readonly Font _btnFont;
            private readonly StringFormat _centerFormat;
            private readonly SolidBrush _bgWindowBrush;
            private readonly SolidBrush _primaryBrush;
            private readonly SolidBrush _primaryHoverBrush;
            private readonly SolidBrush _primaryPressedBrush;
            private readonly SolidBrush _primaryDisabledBrush;
            private readonly SolidBrush _secBrush;
            private readonly SolidBrush _secHoverBrush;
            private readonly SolidBrush _secPressedBrush;
            private readonly SolidBrush _secDisabledBrush;
            private readonly SolidBrush _outlineBrush;
            private readonly SolidBrush _outlineHoverBrush;
            private readonly SolidBrush _outlinePressedBrush;
            private readonly SolidBrush _textPrimaryBrush;
            private readonly SolidBrush _textWhiteBrush;
            private readonly SolidBrush _textMetaBrush;
            private readonly SolidBrush _textCyanBrush;
            private readonly SolidBrush _textDisabledPrimaryBrush;
            private readonly Pen _secBorderPen;
            private readonly Pen _secHoverBorderPen;
            private readonly Pen _secDisabledBorderPen;
            private readonly Pen _accentPen;
            private readonly Pen _outlineBorderPen;
            private readonly Pen _focusPen;

            private GraphicsPath _buttonPath;
            private GraphicsPath _focusPath;
            private bool _hovered;
            private bool _pressed;

            public DarkActionButton(ActionButtonStyle style)
            {
                _style = style;
                SetStyle(
                    ControlStyles.UserPaint |
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.ResizeRedraw |
                    ControlStyles.Selectable,
                    true);

                _btnFont = new Font("Segoe UI Semibold", 8.5f, FontStyle.Bold, GraphicsUnit.Point);
                _centerFormat = CreateStringFormat(StringAlignment.Center);

                _bgWindowBrush = new SolidBrush(BgWindow);
                _primaryBrush = new SolidBrush(AccentCyan);
                _primaryHoverBrush = new SolidBrush(AccentCyanHover);
                _primaryPressedBrush = new SolidBrush(Color.FromArgb(44, 168, 224));
                _primaryDisabledBrush = new SolidBrush(Color.FromArgb(30, 62, 82));

                _secBrush = new SolidBrush(BtnSecondaryBg);
                _secHoverBrush = new SolidBrush(BtnSecondaryHover);
                _secPressedBrush = new SolidBrush(Color.FromArgb(34, 44, 60));
                _secDisabledBrush = new SolidBrush(Color.FromArgb(18, 23, 32));

                _outlineBrush = new SolidBrush(Color.FromArgb(14, 41, 58));
                _outlineHoverBrush = new SolidBrush(Color.FromArgb(20, 54, 76));
                _outlinePressedBrush = new SolidBrush(Color.FromArgb(26, 68, 96));

                _textPrimaryBrush = new SolidBrush(TextPrimary);
                _textWhiteBrush = new SolidBrush(TextWhite);
                _textMetaBrush = new SolidBrush(TextMeta);
                _textCyanBrush = new SolidBrush(AccentCyan);
                _textDisabledPrimaryBrush = new SolidBrush(Color.FromArgb(148, 163, 184));

                _secBorderPen = new Pen(BtnSecondaryBorder, 1f);
                _secHoverBorderPen = new Pen(Color.FromArgb(56, 72, 98), 1f);
                _secDisabledBorderPen = new Pen(BorderCard, 1f);
                _accentPen = new Pen(AccentCyan, 1f);
                _outlineBorderPen = new Pen(Color.FromArgb(110, AccentCyan.R, AccentCyan.G, AccentCyan.B), 1f);
                _focusPen = new Pen(Color.FromArgb(140, TextWhite), 1f);

                Cursor = Cursors.Hand;
                TabStop = true;
            }

            protected override void OnSizeChanged(EventArgs e)
            {
                base.OnSizeChanged(e);
                RebuildPaths();
            }

            protected override void OnMouseEnter(EventArgs e)
            {
                base.OnMouseEnter(e);
                if (!_hovered)
                {
                    _hovered = true;
                    Invalidate();
                }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                if (_hovered || _pressed)
                {
                    _hovered = false;
                    _pressed = false;
                    Invalidate();
                }
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button == MouseButtons.Left && Enabled && !_pressed)
                {
                    _pressed = true;
                    Invalidate();
                }
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (_pressed)
                {
                    _pressed = false;
                    Invalidate();
                }
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                base.OnKeyDown(e);
                if (Enabled && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter))
                {
                    OnClick(EventArgs.Empty);
                }
            }

            protected override void OnEnabledChanged(EventArgs e)
            {
                base.OnEnabledChanged(e);
                Cursor = Enabled ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }

            private void RebuildPaths()
            {
                _buttonPath?.Dispose();
                _focusPath?.Dispose();
                _buttonPath = null;
                _focusPath = null;

                if (Width <= 2 || Height <= 2) return;

                float scale = Math.Max(1f, DeviceDpi / 96f);
                float radius = 6f * scale;
                _buttonPath = CreateRoundedRectPath(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), radius);
                _focusPath = CreateRoundedRectPath(new RectangleF(2.5f, 2.5f, Width - 5.5f, Height - 5.5f), Math.Max(2f, radius - 2f));
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.FillRectangle(_bgWindowBrush, e.ClipRectangle);
                if (_buttonPath == null) RebuildPaths();
                if (_buttonPath == null) return;

                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                SolidBrush fillBrush;
                Pen borderPen = null;
                SolidBrush textBrush;

                if (_style == ActionButtonStyle.PrimaryCyan)
                {
                    if (!Enabled)
                    {
                        fillBrush = _primaryDisabledBrush;
                        textBrush = _textDisabledPrimaryBrush;
                    }
                    else if (_pressed)
                    {
                        fillBrush = _primaryPressedBrush;
                        textBrush = _bgWindowBrush;
                    }
                    else if (_hovered)
                    {
                        fillBrush = _primaryHoverBrush;
                        textBrush = _bgWindowBrush;
                    }
                    else
                    {
                        fillBrush = _primaryBrush;
                        textBrush = _bgWindowBrush;
                    }
                }
                else if (_style == ActionButtonStyle.OutlineCyan)
                {
                    if (!Enabled)
                    {
                        fillBrush = _secDisabledBrush;
                        borderPen = _secDisabledBorderPen;
                        textBrush = _textMetaBrush;
                    }
                    else if (_pressed)
                    {
                        fillBrush = _outlinePressedBrush;
                        borderPen = _accentPen;
                        textBrush = _textWhiteBrush;
                    }
                    else if (_hovered)
                    {
                        fillBrush = _outlineHoverBrush;
                        borderPen = _accentPen;
                        textBrush = _textCyanBrush;
                    }
                    else
                    {
                        fillBrush = _outlineBrush;
                        borderPen = _outlineBorderPen;
                        textBrush = _textCyanBrush;
                    }
                }
                else
                {
                    if (!Enabled)
                    {
                        fillBrush = _secDisabledBrush;
                        borderPen = _secDisabledBorderPen;
                        textBrush = _textMetaBrush;
                    }
                    else if (_pressed)
                    {
                        fillBrush = _secPressedBrush;
                        borderPen = _accentPen;
                        textBrush = _textWhiteBrush;
                    }
                    else if (_hovered)
                    {
                        fillBrush = _secHoverBrush;
                        borderPen = _secHoverBorderPen;
                        textBrush = _textWhiteBrush;
                    }
                    else
                    {
                        fillBrush = _secBrush;
                        borderPen = _secBorderPen;
                        textBrush = _textPrimaryBrush;
                    }
                }

                g.FillPath(fillBrush, _buttonPath);
                if (borderPen != null)
                {
                    g.DrawPath(borderPen, _buttonPath);
                }

                if (Focused && Enabled && _focusPath != null)
                {
                    g.DrawPath(_focusPen, _focusPath);
                }

                g.DrawString(
                    Text,
                    _btnFont,
                    textBrush,
                    new RectangleF(0f, 0f, Width, Height),
                    _centerFormat);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _buttonPath?.Dispose();
                    _focusPath?.Dispose();
                    _btnFont.Dispose();
                    _centerFormat.Dispose();
                    _bgWindowBrush.Dispose();
                    _primaryBrush.Dispose();
                    _primaryHoverBrush.Dispose();
                    _primaryPressedBrush.Dispose();
                    _primaryDisabledBrush.Dispose();
                    _secBrush.Dispose();
                    _secHoverBrush.Dispose();
                    _secPressedBrush.Dispose();
                    _secDisabledBrush.Dispose();
                    _outlineBrush.Dispose();
                    _outlineHoverBrush.Dispose();
                    _outlinePressedBrush.Dispose();
                    _textPrimaryBrush.Dispose();
                    _textWhiteBrush.Dispose();
                    _textMetaBrush.Dispose();
                    _textCyanBrush.Dispose();
                    _textDisabledPrimaryBrush.Dispose();
                    _secBorderPen.Dispose();
                    _secHoverBorderPen.Dispose();
                    _secDisabledBorderPen.Dispose();
                    _accentPen.Dispose();
                    _outlineBorderPen.Dispose();
                    _focusPen.Dispose();
                }
                base.Dispose(disposing);
            }
        }

        private sealed class SmoothCardContainer : Panel
        {
            private readonly System.Windows.Forms.Timer _scrollAnimTimer;
            private readonly Font _emptyFont;
            private readonly SolidBrush _emptyBrush;
            private readonly StringFormat _centerFormat;
            private SectionCardControl[] _cards = Array.Empty<SectionCardControl>();
            private bool _layingOut;
            private string _emptyNotice;

            private int _animStartY;
            private int _animTargetY;
            private int _animStep;
            private const int AnimTotalSteps = 8;

            public SmoothCardContainer()
            {
                SetStyle(
                    ControlStyles.UserPaint |
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.ResizeRedraw,
                    true);
                DoubleBuffered = true;
                AutoScroll = true;

                _emptyFont = new Font("Segoe UI", 9.5f, FontStyle.Regular, GraphicsUnit.Point);
                _emptyBrush = new SolidBrush(TextMeta);
                _centerFormat = CreateStringFormat(StringAlignment.Center);

                _scrollAnimTimer = new System.Windows.Forms.Timer { Interval = 15 };
                _scrollAnimTimer.Tick += (_, _) =>
                {
                    _animStep++;
                    if (_animStep >= AnimTotalSteps)
                    {
                        _scrollAnimTimer.Stop();
                        AutoScrollPosition = new Point(0, _animTargetY);
                        return;
                    }

                    double t = (double)_animStep / AnimTotalSteps;
                    double eased = 1.0 - Math.Pow(1.0 - t, 3.0);
                    int y = (int)Math.Round(_animStartY + ((_animTargetY - _animStartY) * eased));
                    AutoScrollPosition = new Point(0, y);
                };
            }

            public void SetCards(SectionCardControl[] cards)
            {
                _cards = cards ?? Array.Empty<SectionCardControl>();
                SuspendLayout();
                try
                {
                    Controls.Clear();
                    Controls.AddRange(_cards);
                    RelayoutCards();
                }
                finally
                {
                    ResumeLayout(performLayout: true);
                }
            }

            public void SetEmptyNotice(string notice)
            {
                if (!string.Equals(_emptyNotice, notice, StringComparison.Ordinal))
                {
                    _emptyNotice = notice;
                    Invalidate();
                }
            }

            public void SmoothScrollToCard(int index)
            {
                if (index < 0 || index >= _cards.Length || !_cards[index].Visible || !VerticalScroll.Visible)
                {
                    return;
                }

                float scale = Math.Max(1f, DeviceDpi / 96f);
                int padTop = (int)Math.Round(16 * scale);
                int currentY = -AutoScrollPosition.Y;
                int cardContentY = _cards[index].Top + currentY;
                int maxScroll = Math.Max(0, VerticalScroll.Maximum - VerticalScroll.LargeChange + 1);
                int targetY = Math.Clamp(cardContentY - padTop, 0, maxScroll);

                if (targetY == currentY) return;

                _animStartY = currentY;
                _animTargetY = targetY;
                _animStep = 0;
                _scrollAnimTimer.Stop();
                _scrollAnimTimer.Start();
            }

            public void RelayoutCards()
            {
                if (_layingOut || _cards.Length == 0) return;
                _layingOut = true;
                SuspendLayout();
                try
                {
                    float scale = Math.Max(1f, DeviceDpi / 96f);
                    int padX = (int)Math.Round(24 * scale);
                    int padTop = (int)Math.Round(16 * scale);
                    int padBottom = (int)Math.Round(20 * scale);
                    int gap = (int)Math.Round(14 * scale);

                    int scrollOffsetY = AutoScrollPosition.Y;
                    int y = padTop + scrollOffsetY;
                    int cardWidth = Math.Max(160, ClientSize.Width - (padX * 2));
                    bool anyVisible = false;

                    for (int i = 0; i < _cards.Length; i++)
                    {
                        SectionCardControl card = _cards[i];
                        if (!card.Visible) continue;
                        anyVisible = true;
                        int cardHeight = card.CalculatePreferredHeight(DeviceDpi);
                        var targetBounds = new Rectangle(padX, y, cardWidth, cardHeight);
                        if (card.Bounds != targetBounds)
                        {
                            card.Bounds = targetBounds;
                        }
                        y += cardHeight + gap;
                    }

                    int contentHeight = anyVisible ? Math.Max(0, y - scrollOffsetY - gap + padBottom) : 0;
                    Size targetMinSize = new(0, contentHeight);
                    if (AutoScrollMinSize != targetMinSize)
                    {
                        AutoScrollMinSize = targetMinSize;
                    }
                }
                finally
                {
                    ResumeLayout(performLayout: true);
                    _layingOut = false;
                }
            }

            public void ScrollVerticallyBy(int wheelDelta)
            {
                if (!VerticalScroll.Visible || wheelDelta == 0) return;
                _scrollAnimTimer.Stop();

                float scale = Math.Max(1f, DeviceDpi / 96f);
                int step = (int)Math.Round((wheelDelta / 120.0) * 48.0 * scale);
                if (step == 0) step = Math.Sign(wheelDelta);
                int maxScroll = Math.Max(0, VerticalScroll.Maximum - VerticalScroll.LargeChange + 1);
                int currentY = -AutoScrollPosition.Y;
                int nextY = Math.Clamp(currentY - step, 0, maxScroll);
                if (nextY != currentY)
                {
                    AutoScrollPosition = new Point(0, nextY);
                }
            }

            protected override void OnClientSizeChanged(EventArgs e)
            {
                base.OnClientSizeChanged(e);
                RelayoutCards();
            }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                ScrollVerticallyBy(e.Delta);
                if (e is HandledMouseEventArgs hme) hme.Handled = true;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (!string.IsNullOrEmpty(_emptyNotice))
                {
                    e.Graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                    e.Graphics.DrawString(_emptyNotice, _emptyFont, _emptyBrush, ClientRectangle, _centerFormat);
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _scrollAnimTimer.Stop();
                    _scrollAnimTimer.Dispose();
                    _emptyFont.Dispose();
                    _emptyBrush.Dispose();
                    _centerFormat.Dispose();
                }
                base.Dispose(disposing);
            }
        }

        private sealed class WheelScrollFilter : IMessageFilter
        {
            private const int WmMouseWheel = 0x020A;
            private readonly Form _owner;
            private readonly SmoothCardContainer _container;

            public WheelScrollFilter(Form owner, SmoothCardContainer container)
            {
                _owner = owner;
                _container = container;
            }

            public bool PreFilterMessage(ref Message m)
            {
                if (m.Msg != WmMouseWheel || _owner.IsDisposed || _container.IsDisposed)
                {
                    return false;
                }

                if (Form.ActiveForm != _owner)
                {
                    return false;
                }

                Point cursorScreen = Cursor.Position;
                Rectangle containerScreen = _container.RectangleToScreen(_container.ClientRectangle);
                if (!containerScreen.Contains(cursorScreen))
                {
                    return false;
                }

                int delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
                _container.ScrollVerticallyBy(delta);
                return true;
            }
        }

        private sealed class SectionCardControl : Control
        {
            private readonly CategoryTheme _theme;
            private readonly Font _headingFont;
            private readonly Font _badgeFont;
            private readonly Font _labelFont;
            private readonly Font _valueFont;
            private readonly Font _valueChangedFont;
            private readonly Font _metaFont;

            private readonly SolidBrush _bgWindowBrush;
            private readonly SolidBrush _cardBgBrush;
            private readonly SolidBrush _hoverRowBrush;
            private readonly SolidBrush _flashRowBrush;
            private readonly SolidBrush _changedTintBrush;
            private readonly SolidBrush _changedDotBrush;
            private readonly SolidBrush _iconBgBrush;
            private readonly SolidBrush _pillBrush;
            private readonly SolidBrush _textWhiteBrush;
            private readonly SolidBrush _textPrimaryBrush;
            private readonly SolidBrush _textLabelBrush;
            private readonly SolidBrush _textMetaBrush;
            private readonly SolidBrush _accentBrush;
            private readonly SolidBrush _changedTextBrush;
            private readonly SolidBrush _statusRunningBrush;
            private readonly SolidBrush _statusUpdatedBrush;
            private readonly SolidBrush _statusPendingBrush;
            private readonly SolidBrush _statusSlateBrush;
            private readonly SolidBrush _statusFailedBrush;
            private readonly SolidBrush _statusRunningBgBrush;
            private readonly SolidBrush _statusUpdatedBgBrush;
            private readonly SolidBrush _statusPendingBgBrush;
            private readonly SolidBrush _statusSlateBgBrush;
            private readonly SolidBrush _statusFailedBgBrush;

            private readonly Pen _cardBorderPen;
            private readonly Pen _cardHighlightBorderPen;
            private readonly Pen _dividerPen;
            private readonly Pen _iconRingPen;
            private readonly Pen _pillBorderPen;
            private readonly Pen _statusRunningBorderPen;
            private readonly Pen _statusUpdatedBorderPen;
            private readonly Pen _statusPendingBorderPen;
            private readonly Pen _statusSlateBorderPen;
            private readonly Pen _statusFailedBorderPen;
            private Pen _glyphPen;

            private readonly StringFormat _leftEllipsisFormat;
            private readonly StringFormat _rightEllipsisFormat;
            private readonly StringFormat _centerFormat;
            private readonly ToolTip _toolTip;
            private readonly System.Windows.Forms.Timer _copyFlashTimer;

            private IReadOnlyList<CardRowView> _rows = Array.Empty<CardRowView>();
            private int _maxMetaMeasuredWidth;
            private int _hoveredRow = -1;
            private int _flashedRow = -1;
            private bool _hoveringStatusPill;

            private StageState _stageState = StageState.Idle;
            private string _stageBadgeText;
            private string _stageDetailMessage;

            private int _cachedWidth = -1;
            private int _cachedHeight = -1;
            private int _cachedDpi = -1;
            private int _cachedRowCount = -1;
            private StageState _cachedStageState = StageState.Idle;
            private string _cachedBadgeText;
            private string _countText = "0";
            private int _headerH;
            private int _rowH;
            private int _bottomPad;
            private int _padX;
            private int _accentBarW;
            private int _accentInsetY;
            private int _dotDiameter;
            private int _dotGap;
            private int _labelX;
            private int _labelW;
            private int _valueX;
            private int _valueW;
            private int _metaX;
            private int _metaW;
            private RectangleF _iconRect;
            private RectangleF _pillRect;
            private RectangleF _statusPillRect;
            private RectangleF _titleRect;
            private GraphicsPath _cardPath;
            private GraphicsPath _pillPath;
            private GraphicsPath _statusPillPath;

            public string SectionName { get; }
            public StageState CurrentStageState => _stageState;
            public event EventHandler<HardwareIdentityRow> RowCopied;

            public SectionCardControl(string sectionName, CategoryTheme theme)
            {
                SectionName = sectionName ?? string.Empty;
                _theme = theme;

                SetStyle(
                    ControlStyles.UserPaint |
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.ResizeRedraw,
                    true);
                DoubleBuffered = true;
                BackColor = BgWindow;

                _headingFont = new Font("Segoe UI Semibold", 10.5f, FontStyle.Bold, GraphicsUnit.Point);
                _badgeFont = new Font("Segoe UI Semibold", 8.25f, FontStyle.Bold, GraphicsUnit.Point);
                _labelFont = new Font("Segoe UI", 9.25f, FontStyle.Regular, GraphicsUnit.Point);
                _valueFont = new Font("Consolas", 9.5f, FontStyle.Regular, GraphicsUnit.Point);
                _valueChangedFont = new Font("Consolas", 9.5f, FontStyle.Bold, GraphicsUnit.Point);
                _metaFont = new Font("Segoe UI", 8.75f, FontStyle.Regular, GraphicsUnit.Point);

                _bgWindowBrush = new SolidBrush(BgWindow);
                _cardBgBrush = new SolidBrush(BgCard);
                _hoverRowBrush = new SolidBrush(FillRowHover);
                _flashRowBrush = new SolidBrush(Color.FromArgb(26, AccentCyan.R, AccentCyan.G, AccentCyan.B));
                _changedTintBrush = new SolidBrush(Color.FromArgb(12, ChangedDotEmerald.R, ChangedDotEmerald.G, ChangedDotEmerald.B));
                _changedDotBrush = new SolidBrush(ChangedDotEmerald);
                _iconBgBrush = new SolidBrush(_theme.BadgeBg);
                _pillBrush = new SolidBrush(_theme.BadgeBg);

                _textWhiteBrush = new SolidBrush(TextWhite);
                _textPrimaryBrush = new SolidBrush(TextPrimary);
                _textLabelBrush = new SolidBrush(TextLabel);
                _textMetaBrush = new SolidBrush(TextMeta);
                _accentBrush = new SolidBrush(_theme.Accent);
                _changedTextBrush = new SolidBrush(ChangedTextMint);

                _statusRunningBrush = new SolidBrush(StatusPendingAmber);
                _statusUpdatedBrush = new SolidBrush(ChangedDotEmerald);
                _statusPendingBrush = new SolidBrush(StatusPendingAmber);
                _statusSlateBrush = new SolidBrush(StatusSlate);
                _statusFailedBrush = new SolidBrush(StatusErrorRed);

                _statusRunningBgBrush = new SolidBrush(Color.FromArgb(36, StatusScanAmber.R, StatusScanAmber.G, StatusScanAmber.B));
                _statusUpdatedBgBrush = new SolidBrush(Color.FromArgb(28, ChangedDotEmerald.R, ChangedDotEmerald.G, ChangedDotEmerald.B));
                _statusPendingBgBrush = new SolidBrush(Color.FromArgb(30, StatusPendingAmber.R, StatusPendingAmber.G, StatusPendingAmber.B));
                _statusSlateBgBrush = new SolidBrush(Color.FromArgb(28, StatusSlate.R, StatusSlate.G, StatusSlate.B));
                _statusFailedBgBrush = new SolidBrush(Color.FromArgb(32, StatusErrorRed.R, StatusErrorRed.G, StatusErrorRed.B));

                _cardBorderPen = new Pen(BorderCard, 1f);
                _cardHighlightBorderPen = new Pen(Color.FromArgb(145, StatusScanAmber.R, StatusScanAmber.G, StatusScanAmber.B), 1.5f);
                _dividerPen = new Pen(DividerRow, 1f);
                _iconRingPen = new Pen(Color.FromArgb(78, _theme.Accent.R, _theme.Accent.G, _theme.Accent.B), 1f);
                _pillBorderPen = new Pen(Color.FromArgb(70, _theme.Accent.R, _theme.Accent.G, _theme.Accent.B), 1f);
                _statusRunningBorderPen = new Pen(Color.FromArgb(135, StatusScanAmber.R, StatusScanAmber.G, StatusScanAmber.B), 1f);
                _statusUpdatedBorderPen = new Pen(Color.FromArgb(120, ChangedDotEmerald.R, ChangedDotEmerald.G, ChangedDotEmerald.B), 1f);
                _statusPendingBorderPen = new Pen(Color.FromArgb(120, StatusPendingAmber.R, StatusPendingAmber.G, StatusPendingAmber.B), 1f);
                _statusSlateBorderPen = new Pen(Color.FromArgb(115, StatusSlate.R, StatusSlate.G, StatusSlate.B), 1f);
                _statusFailedBorderPen = new Pen(Color.FromArgb(130, StatusErrorRed.R, StatusErrorRed.G, StatusErrorRed.B), 1f);
                _glyphPen = CreateGlyphPen(_theme.Accent, 1f);

                _leftEllipsisFormat = CreateStringFormat(StringAlignment.Near);
                _rightEllipsisFormat = CreateStringFormat(StringAlignment.Far);
                _centerFormat = CreateStringFormat(StringAlignment.Center);

                _toolTip = new ToolTip
                {
                    AutoPopDelay = 7000,
                    InitialDelay = 420,
                    ReshowDelay = 180,
                    ShowAlways = true
                };

                _copyFlashTimer = new System.Windows.Forms.Timer { Interval = 260 };
                _copyFlashTimer.Tick += (_, _) =>
                {
                    _copyFlashTimer.Stop();
                    int prevFlash = _flashedRow;
                    _flashedRow = -1;
                    InvalidateRow(prevFlash);
                };
            }

            private static Pen CreateGlyphPen(Color accent, float scale)
            {
                return new Pen(accent, 1.45f * scale)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round
                };
            }

            public void SetStageStatus(StageState state, string badgeText, string detailMessage)
            {
                _stageState = state;
                _stageBadgeText = badgeText;
                _stageDetailMessage = detailMessage;

                if (_hoveringStatusPill)
                {
                    UpdateStatusPillTooltip();
                }

                UpdateCachedGeometry();
                Invalidate();
            }

            public void ClearStageStatus()
            {
                if (_stageState == StageState.Idle &&
                    string.IsNullOrEmpty(_stageBadgeText) &&
                    string.IsNullOrEmpty(_stageDetailMessage))
                {
                    return;
                }

                _hoveringStatusPill = false;
                SetStageStatus(StageState.Idle, null, null);
            }

            public void SetRows(IReadOnlyList<CardRowView> rows)
            {
                _rows = rows ?? Array.Empty<CardRowView>();
                _hoveredRow = -1;
                _flashedRow = -1;
                _countText = _rows.Count.ToString();
                _cachedRowCount = -1;
                if (!_hoveringStatusPill)
                {
                    _toolTip.SetToolTip(this, null);
                }

                int maxMeta = 0;
                for (int i = 0; i < _rows.Count; i++)
                {
                    string meta = _rows[i].Row.RightMeta;
                    if (!string.IsNullOrWhiteSpace(meta))
                    {
                        int w = TextRenderer.MeasureText(meta, _metaFont, Size.Empty, TextFormatFlags.NoPadding).Width;
                        if (w > maxMeta) maxMeta = w;
                    }
                }
                _maxMetaMeasuredWidth = maxMeta;

                UpdateCachedGeometry();
                Invalidate();
            }

            public int CalculatePreferredHeight(int dpi)
            {
                float scale = Math.Max(1f, dpi / 96f);
                int headerH = (int)Math.Round(44 * scale);
                int rowH = (int)Math.Round(34 * scale);
                int bottomPad = (int)Math.Round(10 * scale);
                int rowCount = Math.Max(1, _rows.Count);
                return headerH + (rowCount * rowH) + bottomPad;
            }

            protected override void OnSizeChanged(EventArgs e)
            {
                base.OnSizeChanged(e);
                UpdateCachedGeometry();
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                bool overPill = _stageState != StageState.Idle &&
                                !_statusPillRect.IsEmpty &&
                                _statusPillRect.Contains(e.Location);
                int newHover = overPill ? -1 : HitTestRow(e.Y);

                if (overPill != _hoveringStatusPill)
                {
                    _hoveringStatusPill = overPill;
                    if (_hoveringStatusPill)
                    {
                        int prevRow = _hoveredRow;
                        _hoveredRow = -1;
                        Cursor = Cursors.Default;
                        UpdateStatusPillTooltip();
                        InvalidateRow(prevRow);
                        return;
                    }
                }

                if (_hoveringStatusPill)
                {
                    return;
                }

                if (newHover == _hoveredRow) return;

                int oldHover = _hoveredRow;
                _hoveredRow = newHover;
                Cursor = _hoveredRow >= 0 ? Cursors.Hand : Cursors.Default;
                UpdateHoverTooltip(_hoveredRow);

                InvalidateRow(oldHover);
                InvalidateRow(newHover);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                bool hadPillHover = _hoveringStatusPill;
                _hoveringStatusPill = false;

                if (_hoveredRow != -1)
                {
                    int oldHover = _hoveredRow;
                    _hoveredRow = -1;
                    Cursor = Cursors.Default;
                    _toolTip.SetToolTip(this, null);
                    InvalidateRow(oldHover);
                }
                else if (hadPillHover)
                {
                    _toolTip.SetToolTip(this, null);
                }
            }

            protected override void OnMouseClick(MouseEventArgs e)
            {
                base.OnMouseClick(e);
                if (e.Button != MouseButtons.Left) return;

                int hit = HitTestRow(e.Y);
                if (hit >= 0 && hit < _rows.Count)
                {
                    int oldFlash = _flashedRow;
                    _flashedRow = hit;
                    _copyFlashTimer.Stop();
                    _copyFlashTimer.Start();
                    if (oldFlash != hit) InvalidateRow(oldFlash);
                    InvalidateRow(hit);
                    RowCopied?.Invoke(this, _rows[hit].Row);
                }
            }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                if (Parent is SmoothCardContainer container)
                {
                    container.ScrollVerticallyBy(e.Delta);
                    if (e is HandledMouseEventArgs hme) hme.Handled = true;
                    return;
                }
                base.OnMouseWheel(e);
            }

            private Rectangle GetRowRect(int rowIndex)
            {
                if (rowIndex < 0 || rowIndex >= _rows.Count || Width <= 2)
                {
                    return Rectangle.Empty;
                }
                EnsureGeometry();
                return new Rectangle(1, _headerH + (rowIndex * _rowH), Width - 2, _rowH);
            }

            private void InvalidateRow(int rowIndex)
            {
                Rectangle rect = GetRowRect(rowIndex);
                if (!rect.IsEmpty)
                {
                    Invalidate(rect);
                }
            }

            private int HitTestRow(int y)
            {
                if (_rows.Count == 0) return -1;
                EnsureGeometry();
                if (y < _headerH) return -1;
                int idx = (y - _headerH) / _rowH;
                return idx >= 0 && idx < _rows.Count ? idx : -1;
            }

            private void UpdateStatusPillTooltip()
            {
                if (_stageState == StageState.Idle || string.IsNullOrWhiteSpace(_stageBadgeText))
                {
                    _toolTip.SetToolTip(this, null);
                    return;
                }

                string tip = string.IsNullOrWhiteSpace(_stageDetailMessage)
                    ? $"{SectionName} · {_stageBadgeText}"
                    : $"{SectionName} · {_stageBadgeText}\n{_stageDetailMessage}";
                _toolTip.SetToolTip(this, tip);
            }

            private void UpdateHoverTooltip(int rowIndex)
            {
                if (rowIndex < 0 || rowIndex >= _rows.Count)
                {
                    _toolTip.SetToolTip(this, null);
                    return;
                }

                CardRowView item = _rows[rowIndex];
                string tip = $"{item.Row.Label}: {item.Row.Value}";
                if (!string.IsNullOrWhiteSpace(item.Row.RightMeta))
                {
                    tip += $"\n{item.Row.RightMeta}";
                }
                if (item.IsChanged)
                {
                    tip += $"\nBaseline: {item.BaselineValue}";
                }
                tip += "\nClick to copy value";
                _toolTip.SetToolTip(this, tip);
            }

            private void EnsureGeometry()
            {
                int dpi = DeviceDpi;
                if (_cachedWidth != Width ||
                    _cachedHeight != Height ||
                    _cachedDpi != dpi ||
                    _cachedRowCount != _rows.Count ||
                    _cachedStageState != _stageState ||
                    !string.Equals(_cachedBadgeText, _stageBadgeText, StringComparison.Ordinal) ||
                    _cardPath == null)
                {
                    UpdateCachedGeometry();
                }
            }

            private void UpdateCachedGeometry()
            {
                int dpi = DeviceDpi;
                float scale = Math.Max(1f, dpi / 96f);

                _cachedWidth = Width;
                _cachedHeight = Height;
                _cachedDpi = dpi;
                _cachedRowCount = _rows.Count;
                _cachedStageState = _stageState;
                _cachedBadgeText = _stageBadgeText;

                _headerH = (int)Math.Round(44 * scale);
                _rowH = (int)Math.Round(34 * scale);
                _bottomPad = (int)Math.Round(10 * scale);
                _padX = (int)Math.Round(16 * scale);
                _accentBarW = (int)Math.Ceiling(2.5f * scale);
                _accentInsetY = (int)Math.Round(10 * scale);
                _dotDiameter = (int)Math.Round(6 * scale);
                _dotGap = (int)Math.Round(7 * scale);

                _cardPath?.Dispose();
                _pillPath?.Dispose();
                _statusPillPath?.Dispose();
                _cardPath = null;
                _pillPath = null;
                _statusPillPath = null;
                _statusPillRect = RectangleF.Empty;

                if (Width <= 2 || Height <= 2) return;

                float radius = 10f * scale;
                _cardPath = CreateRoundedRectPath(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), radius);

                int badgeSize = (int)Math.Round(26 * scale);
                int badgeY = (_headerH - badgeSize) / 2;
                _iconRect = new RectangleF(_padX, badgeY, badgeSize, badgeSize);

                _glyphPen?.Dispose();
                _glyphPen = CreateGlyphPen(_theme.Accent, scale);

                Size countSize = TextRenderer.MeasureText(_countText, _badgeFont, Size.Empty, TextFormatFlags.NoPadding);
                int pillW = Math.Max((int)Math.Round(28 * scale), countSize.Width + (int)Math.Round(16 * scale));
                int pillH = (int)Math.Round(20 * scale);
                int pillX = Width - _padX - pillW;
                int pillY = (_headerH - pillH) / 2;
                _pillRect = new RectangleF(pillX, pillY, pillW, pillH);
                _pillPath = CreateRoundedRectPath(_pillRect, pillH / 2f);

                int rightTitleLimit = pillX;
                if (_stageState != StageState.Idle && !string.IsNullOrWhiteSpace(_stageBadgeText))
                {
                    Size statusSize = TextRenderer.MeasureText(_stageBadgeText, _badgeFont, Size.Empty, TextFormatFlags.NoPadding);
                    int statusGap = (int)Math.Round(8 * scale);
                    int statusW = Math.Max((int)Math.Round(58 * scale), statusSize.Width + (int)Math.Round(18 * scale));
                    int statusX = pillX - statusGap - statusW;
                    _statusPillRect = new RectangleF(statusX, pillY, statusW, pillH);
                    _statusPillPath = CreateRoundedRectPath(_statusPillRect, pillH / 2f);
                    rightTitleLimit = statusX;
                }

                int titleX = _padX + badgeSize + (int)Math.Round(10 * scale);
                int titleW = Math.Max(40, rightTitleLimit - titleX - (int)Math.Round(10 * scale));
                _titleRect = new RectangleF(titleX, 0f, titleW, _headerH);

                int availW = Math.Max(120, Width - (_padX * 2));
                int gap = (int)Math.Round(14 * scale);
                _labelW = Math.Clamp((int)(availW * 0.25f), (int)(155 * scale), (int)(235 * scale));

                int maxMetaAllowed = (int)(availW * 0.27f);
                _metaW = _maxMetaMeasuredWidth > 0
                    ? Math.Min(maxMetaAllowed, _maxMetaMeasuredWidth + (int)Math.Round(12 * scale))
                    : 0;
                _valueW = Math.Max(80, availW - _labelW - gap - (_metaW > 0 ? _metaW + gap : 0));

                _labelX = _padX;
                _valueX = _labelX + _labelW + gap;
                _metaX = _valueX + _valueW + gap;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                EnsureGeometry();
                if (_cardPath == null) return;

                Graphics g = e.Graphics;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                Rectangle clip = e.ClipRectangle;
                if (clip.IsEmpty) clip = ClientRectangle;

                int rowsTotalHeight = Math.Max(1, _rows.Count) * _rowH;
                bool isInteriorRowOnly =
                    _rows.Count > 0 &&
                    clip.Left >= 1 &&
                    clip.Right <= Width - 1 &&
                    clip.Top >= _headerH &&
                    clip.Bottom <= _headerH + rowsTotalHeight;

                if (!isInteriorRowOnly)
                {
                    g.FillRectangle(_bgWindowBrush, clip);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.FillPath(_cardBgBrush, _cardPath);

                    if (clip.Top < _headerH)
                    {
                        PaintHeader(g);
                    }
                }

                if (_rows.Count == 0)
                {
                    if (clip.Bottom > _headerH && clip.Top < _headerH + _rowH)
                    {
                        g.DrawString(
                            "No entries reported",
                            _labelFont,
                            _textMetaBrush,
                            new RectangleF(_padX, _headerH, Math.Max(40, Width - _padX * 2), _rowH),
                            _leftEllipsisFormat);
                    }
                }
                else
                {
                    int firstVisible = Math.Max(0, (clip.Top - _headerH) / _rowH);
                    int lastVisible = Math.Min(_rows.Count - 1, (clip.Bottom - 1 - _headerH) / _rowH);

                    if (lastVisible >= firstVisible)
                    {
                        for (int i = firstVisible; i <= lastVisible; i++)
                        {
                            int y = _headerH + (i * _rowH);
                            CardRowView item = _rows[i];

                            g.SmoothingMode = SmoothingMode.Default;
                            if (i == _flashedRow)
                            {
                                g.FillRectangle(_flashRowBrush, 1, y, Width - 2, _rowH);
                            }
                            else if (i == _hoveredRow)
                            {
                                g.FillRectangle(_hoverRowBrush, 1, y, Width - 2, _rowH);
                            }
                            else if (item.IsChanged)
                            {
                                g.FillRectangle(_cardBgBrush, 1, y, Width - 2, _rowH);
                                g.FillRectangle(_changedTintBrush, 1, y, Width - 2, _rowH);
                            }
                            else if (isInteriorRowOnly)
                            {
                                g.FillRectangle(_cardBgBrush, 1, y, Width - 2, _rowH);
                            }

                            if (i > 0)
                            {
                                g.DrawLine(_dividerPen, _padX, y, Width - _padX, y);
                            }

                            g.DrawString(
                                item.Row.Label,
                                _labelFont,
                                _textLabelBrush,
                                new RectangleF(_labelX, y, _labelW, _rowH),
                                _leftEllipsisFormat);

                            float valX = _valueX;
                            float valW = _valueW;
                            if (item.IsChanged)
                            {
                                float dotY = y + ((_rowH - _dotDiameter) / 2f);
                                g.SmoothingMode = SmoothingMode.AntiAlias;
                                g.FillEllipse(_changedDotBrush, valX, dotY, _dotDiameter, _dotDiameter);
                                g.SmoothingMode = SmoothingMode.Default;
                                valX += _dotDiameter + _dotGap;
                                valW = Math.Max(40f, valW - (_dotDiameter + _dotGap));
                            }

                            SolidBrush valBrush = item.IsChanged
                                ? _changedTextBrush
                                : (item.IsPlaceholder ? _textMetaBrush : _textPrimaryBrush);
                            Font valFont = item.IsChanged ? _valueChangedFont : _valueFont;

                            g.DrawString(
                                item.Row.Value,
                                valFont,
                                valBrush,
                                new RectangleF(valX, y, valW, _rowH),
                                _leftEllipsisFormat);

                            if (_metaW > 0 && !string.IsNullOrEmpty(item.Row.RightMeta))
                            {
                                g.DrawString(
                                    item.Row.RightMeta,
                                    _metaFont,
                                    _textMetaBrush,
                                    new RectangleF(_metaX, y, _metaW, _rowH),
                                    _rightEllipsisFormat);
                            }
                        }
                    }
                }

                if (!isInteriorRowOnly)
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    Pen borderPen = _stageState == StageState.Running ? _cardHighlightBorderPen : _cardBorderPen;
                    g.DrawPath(borderPen, _cardPath);
                }
            }

            private void PaintHeader(Graphics g)
            {
                float scale = Math.Max(1f, _cachedDpi / 96f);

                g.SmoothingMode = SmoothingMode.Default;
                g.FillRectangle(_accentBrush, 1, _accentInsetY, _accentBarW, _headerH - (_accentInsetY * 2));

                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillEllipse(_iconBgBrush, _iconRect);
                g.DrawEllipse(_iconRingPen, _iconRect);
                DrawSectionGlyph(g, SectionName, _iconRect, scale, _glyphPen);

                if (_statusPillPath != null && _stageState != StageState.Idle && !string.IsNullOrWhiteSpace(_stageBadgeText))
                {
                    var (bgBrush, borderPen, textBrush) = GetStageStatusVisuals(_stageState);
                    g.FillPath(bgBrush, _statusPillPath);
                    g.DrawPath(borderPen, _statusPillPath);
                    g.DrawString(_stageBadgeText, _badgeFont, textBrush, _statusPillRect, _centerFormat);
                }

                if (_pillPath != null)
                {
                    g.FillPath(_pillBrush, _pillPath);
                    g.DrawPath(_pillBorderPen, _pillPath);
                }

                g.DrawString(SectionName, _headingFont, _textWhiteBrush, _titleRect, _leftEllipsisFormat);
                g.DrawString(_countText, _badgeFont, _accentBrush, _pillRect, _centerFormat);

                g.SmoothingMode = SmoothingMode.Default;
                g.DrawLine(_dividerPen, 1, _headerH - 1, Width - 2, _headerH - 1);
            }

            private (SolidBrush BgBrush, Pen BorderPen, SolidBrush TextBrush) GetStageStatusVisuals(StageState state) => state switch
            {
                StageState.Running => (_statusRunningBgBrush, _statusRunningBorderPen, _statusRunningBrush),
                StageState.Updated => (_statusUpdatedBgBrush, _statusUpdatedBorderPen, _statusUpdatedBrush),
                StageState.PendingReboot => (_statusPendingBgBrush, _statusPendingBorderPen, _statusPendingBrush),
                StageState.NeedsKernel => (_statusSlateBgBrush, _statusSlateBorderPen, _statusSlateBrush),
                StageState.Failed => (_statusFailedBgBrush, _statusFailedBorderPen, _statusFailedBrush),
                _ => (_pillBrush, _pillBorderPen, _accentBrush)
            };

            private static void DrawSectionGlyph(Graphics g, string sectionName, RectangleF box, float scale, Pen pen)
            {
                float cx = box.X + (box.Width / 2f);
                float cy = box.Y + (box.Height / 2f);
                float r = 5.5f * scale;

                switch (sectionName)
                {
                    case "Disks":
                        g.DrawRectangle(pen, cx - r, cy - r + (1f * scale), r * 2f, r * 0.8f);
                        g.DrawRectangle(pen, cx - r, cy + (1f * scale), r * 2f, r * 0.8f);
                        break;

                    case "SMBIOS":
                        g.DrawRectangle(pen, cx - (4f * scale), cy - (4f * scale), 8f * scale, 8f * scale);
                        g.DrawLine(pen, cx - (6f * scale), cy - (2f * scale), cx - (4f * scale), cy - (2f * scale));
                        g.DrawLine(pen, cx - (6f * scale), cy + (2f * scale), cx - (4f * scale), cy + (2f * scale));
                        g.DrawLine(pen, cx + (4f * scale), cy - (2f * scale), cx + (6f * scale), cy - (2f * scale));
                        g.DrawLine(pen, cx + (4f * scale), cy + (2f * scale), cx + (6f * scale), cy + (2f * scale));
                        break;

                    case "Network":
                        g.DrawEllipse(pen, cx - r, cy - r, r * 2f, r * 2f);
                        g.DrawLine(pen, cx - r, cy, cx + r, cy);
                        g.DrawEllipse(pen, cx - (r * 0.45f), cy - r, r * 0.9f, r * 2f);
                        break;

                    case "System":
                        g.DrawRectangle(pen, cx - r, cy - (4.5f * scale), r * 2f, 9f * scale);
                        g.DrawLine(pen, cx - r, cy - (1.5f * scale), cx + r, cy - (1.5f * scale));
                        break;

                    case "Volumes":
                        g.DrawRectangle(pen, cx - r, cy - (4.5f * scale), r * 2f, 9f * scale);
                        g.DrawLine(pen, cx, cy - (4.5f * scale), cx, cy + (4.5f * scale));
                        break;

                    case "Monitor":
                        g.DrawRectangle(pen, cx - r, cy - (5f * scale), r * 2f, 7.5f * scale);
                        g.DrawLine(pen, cx, cy + (2.5f * scale), cx, cy + (5f * scale));
                        g.DrawLine(pen, cx - (3.5f * scale), cy + (5f * scale), cx + (3.5f * scale), cy + (5f * scale));
                        break;
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _copyFlashTimer.Stop();
                    _copyFlashTimer.Dispose();
                    _toolTip.Dispose();

                    _cardPath?.Dispose();
                    _pillPath?.Dispose();
                    _statusPillPath?.Dispose();

                    _headingFont.Dispose();
                    _badgeFont.Dispose();
                    _labelFont.Dispose();
                    _valueFont.Dispose();
                    _valueChangedFont.Dispose();
                    _metaFont.Dispose();

                    _bgWindowBrush.Dispose();
                    _cardBgBrush.Dispose();
                    _hoverRowBrush.Dispose();
                    _flashRowBrush.Dispose();
                    _changedTintBrush.Dispose();
                    _changedDotBrush.Dispose();
                    _iconBgBrush.Dispose();
                    _pillBrush.Dispose();
                    _textWhiteBrush.Dispose();
                    _textPrimaryBrush.Dispose();
                    _textLabelBrush.Dispose();
                    _textMetaBrush.Dispose();
                    _accentBrush.Dispose();
                    _changedTextBrush.Dispose();
                    _statusRunningBrush.Dispose();
                    _statusUpdatedBrush.Dispose();
                    _statusPendingBrush.Dispose();
                    _statusSlateBrush.Dispose();
                    _statusFailedBrush.Dispose();
                    _statusRunningBgBrush.Dispose();
                    _statusUpdatedBgBrush.Dispose();
                    _statusPendingBgBrush.Dispose();
                    _statusSlateBgBrush.Dispose();
                    _statusFailedBgBrush.Dispose();

                    _cardBorderPen.Dispose();
                    _cardHighlightBorderPen.Dispose();
                    _dividerPen.Dispose();
                    _iconRingPen.Dispose();
                    _pillBorderPen.Dispose();
                    _statusRunningBorderPen.Dispose();
                    _statusUpdatedBorderPen.Dispose();
                    _statusPendingBorderPen.Dispose();
                    _statusSlateBorderPen.Dispose();
                    _statusFailedBorderPen.Dispose();
                    _glyphPen?.Dispose();

                    _leftEllipsisFormat.Dispose();
                    _rightEllipsisFormat.Dispose();
                    _centerFormat.Dispose();
                }
                base.Dispose(disposing);
            }
        }

        private sealed class FooterBar : Panel
        {
            private enum FooterStateKind { Busy, Ready, Feedback, Error }

            private const string VersionStamp = "FullHWIDTempEngine · 2026.12";

            private readonly Font _statusFont;
            private readonly Font _linkFont;
            private readonly Font _stampFont;
            private readonly SolidBrush _footerBgBrush;
            private readonly Pen _topBorderPen;
            private readonly SolidBrush _amberBrush;
            private readonly SolidBrush _greenBrush;
            private readonly SolidBrush _cyanBrush;
            private readonly SolidBrush _errorBrush;
            private readonly SolidBrush _textLabelBrush;
            private readonly SolidBrush _textMetaBrush;
            private readonly StringFormat _leftFormat;
            private readonly StringFormat _rightFormat;
            private readonly StringFormat _centerFormat;
            private readonly ToolTip _toolTip;

            private FooterStateKind _stateKind = FooterStateKind.Busy;
            private string _statusText = "SCANNING...";
            private string _logPath;
            private Rectangle _logHitRect;
            private RectangleF _stampRect;
            private int _logHitWidth;
            private int _stampWidth;
            private bool _logHovered;

            public event EventHandler LogClicked;

            public FooterBar()
            {
                SetStyle(
                    ControlStyles.UserPaint |
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.ResizeRedraw,
                    true);

                BackColor = FooterBg;
                _statusFont = new Font("Segoe UI Semibold", 8.25f, FontStyle.Bold, GraphicsUnit.Point);
                _linkFont = new Font("Segoe UI Semibold", 8.25f, FontStyle.Bold, GraphicsUnit.Point);
                _stampFont = new Font("Segoe UI", 8.25f, FontStyle.Regular, GraphicsUnit.Point);
                _footerBgBrush = new SolidBrush(FooterBg);
                _topBorderPen = new Pen(BorderCard, 1f);
                _amberBrush = new SolidBrush(StatusScanAmber);
                _greenBrush = new SolidBrush(StatusReadyGreen);
                _cyanBrush = new SolidBrush(AccentCyan);
                _errorBrush = new SolidBrush(StatusErrorRed);
                _textLabelBrush = new SolidBrush(TextLabel);
                _textMetaBrush = new SolidBrush(TextMeta);
                _leftFormat = CreateStringFormat(StringAlignment.Near);
                _rightFormat = CreateStringFormat(StringAlignment.Far);
                _centerFormat = CreateStringFormat(StringAlignment.Center);
                _toolTip = new ToolTip { AutoPopDelay = 8000, InitialDelay = 400 };
                UpdateMetrics(96);
            }

            public void UpdateMetrics(int dpi)
            {
                float scale = Math.Max(1f, dpi / 96f);
                Height = (int)Math.Round(30 * scale);
                Size logSize = TextRenderer.MeasureText("LOG", _linkFont, Size.Empty, TextFormatFlags.NoPadding);
                _logHitWidth = logSize.Width + (int)Math.Round(12 * scale);
                Size stampSize = TextRenderer.MeasureText(VersionStamp, _stampFont, Size.Empty, TextFormatFlags.NoPadding);
                _stampWidth = stampSize.Width + (int)Math.Round(6 * scale);
                UpdateRightHitRects();
                Invalidate();
            }

            protected override void OnSizeChanged(EventArgs e)
            {
                base.OnSizeChanged(e);
                UpdateRightHitRects();
            }

            private void UpdateRightHitRects()
            {
                if (Width <= 0 || Height <= 2)
                {
                    _logHitRect = Rectangle.Empty;
                    _stampRect = RectangleF.Empty;
                    return;
                }

                float scale = Math.Max(1f, DeviceDpi / 96f);
                int padX = (int)Math.Round(24 * scale);
                int stampX = Width - padX - _stampWidth;
                _stampRect = new RectangleF(stampX, 1f, _stampWidth, Height - 2f);

                if (string.IsNullOrWhiteSpace(_logPath))
                {
                    _logHitRect = Rectangle.Empty;
                    return;
                }

                int hitX = stampX - (int)Math.Round(12 * scale) - _logHitWidth;
                _logHitRect = new Rectangle(hitX, 1, _logHitWidth, Height - 2);
            }

            public void SetBusyState(string text)
            {
                _stateKind = FooterStateKind.Busy;
                _statusText = string.IsNullOrWhiteSpace(text) ? "SCANNING..." : text;
                _toolTip.SetToolTip(this, null);
                Invalidate();
            }

            public void SetReadyState(
                int totalValues,
                int sectionCount,
                IReadOnlyList<string> diagnostics,
                string customStatusText = null)
            {
                _stateKind = FooterStateKind.Ready;
                _statusText = !string.IsNullOrWhiteSpace(customStatusText)
                    ? customStatusText
                    : $"READ COMPLETE · {totalValues} VALUES · {sectionCount} SECTIONS";
                _toolTip.SetToolTip(
                    this,
                    diagnostics != null && diagnostics.Count > 0
                        ? string.Join(Environment.NewLine, diagnostics)
                        : null);
                Invalidate();
            }

            public void SetFeedbackState(string message)
            {
                _stateKind = FooterStateKind.Feedback;
                _statusText = message ?? string.Empty;
                Invalidate();
            }

            public void SetErrorState(string message)
            {
                _stateKind = FooterStateKind.Error;
                _statusText = string.IsNullOrWhiteSpace(message) ? "ERROR" : message;
                _toolTip.SetToolTip(this, _statusText);
                Invalidate();
            }

            public void SetLogTarget(string logPath)
            {
                _logPath = logPath;
                if (string.IsNullOrWhiteSpace(_logPath))
                {
                    _logHovered = false;
                    Cursor = Cursors.Default;
                }
                UpdateRightHitRects();
                Invalidate();
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                bool hasLog = !string.IsNullOrWhiteSpace(_logPath);
                bool overLog = hasLog && _logHitRect.Contains(e.Location);
                if (overLog != _logHovered)
                {
                    _logHovered = overLog;
                    Cursor = overLog ? Cursors.Hand : Cursors.Default;
                    _toolTip.SetToolTip(this, overLog ? @"Open Out\last_run.log in Notepad" : null);
                    if (!_logHitRect.IsEmpty) Invalidate(_logHitRect);
                }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                if (_logHovered)
                {
                    _logHovered = false;
                    Cursor = Cursors.Default;
                    if (!_logHitRect.IsEmpty) Invalidate(_logHitRect);
                }
            }

            protected override void OnMouseClick(MouseEventArgs e)
            {
                base.OnMouseClick(e);
                if (e.Button == MouseButtons.Left &&
                    !string.IsNullOrWhiteSpace(_logPath) &&
                    _logHitRect.Contains(e.Location))
                {
                    LogClicked?.Invoke(this, EventArgs.Empty);
                }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.FillRectangle(_footerBgBrush, e.ClipRectangle);
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                float scale = Math.Max(1f, DeviceDpi / 96f);
                int padX = (int)Math.Round(24 * scale);

                g.DrawLine(_topBorderPen, 0, 0, Width, 0);

                int rightLimit = (int)_stampRect.Left - (int)Math.Round(12 * scale);
                if (!_stampRect.IsEmpty)
                {
                    g.DrawString(VersionStamp, _stampFont, _textMetaBrush, _stampRect, _rightFormat);
                }

                if (!string.IsNullOrWhiteSpace(_logPath) && !_logHitRect.IsEmpty)
                {
                    rightLimit = _logHitRect.Left - (int)Math.Round(12 * scale);
                    g.DrawString(
                        "LOG",
                        _linkFont,
                        _logHovered ? _cyanBrush : _textMetaBrush,
                        _logHitRect,
                        _centerFormat);
                }

                SolidBrush dotBrush = _stateKind switch
                {
                    FooterStateKind.Ready => _greenBrush,
                    FooterStateKind.Feedback => _cyanBrush,
                    FooterStateKind.Error => _errorBrush,
                    _ => _amberBrush
                };

                SolidBrush textBrush = _stateKind == FooterStateKind.Error
                    ? _errorBrush
                    : _textLabelBrush;

                float dotSize = 8f * scale;
                float dotY = (Height - dotSize) / 2f;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillEllipse(dotBrush, padX, dotY, dotSize, dotSize);

                float textX = padX + dotSize + (10f * scale);
                float textW = Math.Max(40f, rightLimit - textX);
                g.DrawString(
                    _statusText,
                    _statusFont,
                    textBrush,
                    new RectangleF(textX, 1f, textW, Height - 2f),
                    _leftFormat);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _toolTip.Dispose();
                    _statusFont.Dispose();
                    _linkFont.Dispose();
                    _stampFont.Dispose();
                    _footerBgBrush.Dispose();
                    _topBorderPen.Dispose();
                    _amberBrush.Dispose();
                    _greenBrush.Dispose();
                    _cyanBrush.Dispose();
                    _errorBrush.Dispose();
                    _textLabelBrush.Dispose();
                    _textMetaBrush.Dispose();
                    _leftFormat.Dispose();
                    _rightFormat.Dispose();
                    _centerFormat.Dispose();
                }
                base.Dispose(disposing);
            }
        }

        private static GraphicsPath CreateRoundedRectPath(RectangleF rect, float radius)
        {
            var path = new GraphicsPath();
            float d = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
            if (d <= 0.5f)
            {
                path.AddRectangle(rect);
                return path;
            }

            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        #endregion
    }
}
