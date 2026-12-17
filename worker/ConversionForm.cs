using System.Drawing;
using System.Windows.Forms;

namespace ContextConvert.Worker;

internal sealed class ConversionForm : Form
{
    private readonly ConversionJob _job;
    private readonly Label _statusLabel;
    private readonly ProgressBar _progressBar;
    private readonly TextBox _resultsBox;
    private readonly Button _cancelButton;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly System.Windows.Forms.Timer _revealTimer = new() { Interval = 700 };
    private bool _finished;

    public ConversionForm(ConversionJob job)
    {
        _job = job;
        Text = job.IsCompression ? "ContextConvert · Compress" : "ContextConvert";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = true;
        ShowInTaskbar = false;
        Opacity = 0;
        ClientSize = new Size(540, 270);
        Font = new Font("Segoe UI", 9F, FontStyle.Regular, GraphicsUnit.Point);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(16),
            ColumnCount = 1,
            RowCount = 4
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _statusLabel = new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            Text = job.IsCompression ? "Compressing…" : "Starting conversion…",
            Padding = new Padding(0, 0, 0, 8)
        };
        _progressBar = new ProgressBar
        {
            Dock = DockStyle.Fill,
            Style = ProgressBarStyle.Marquee,
            MarqueeAnimationSpeed = 24
        };
        _resultsBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            WordWrap = true,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = SystemColors.Window
        };
        _cancelButton = new Button
        {
            Text = "Cancel",
            AutoSize = true,
            MinimumSize = new Size(90, 30),
            Anchor = AnchorStyles.Right
        };
        _cancelButton.Click += CancelButton_Click;
        _revealTimer.Tick += (_, _) => RevealWindow();

        var buttonPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            AutoSize = true
        };
        buttonPanel.Controls.Add(_cancelButton);

        layout.Controls.Add(_statusLabel, 0, 0);
        layout.Controls.Add(_progressBar, 0, 1);
        layout.Controls.Add(_resultsBox, 0, 2);
        layout.Controls.Add(buttonPanel, 0, 3);
        Controls.Add(layout);
        Shown += ConversionForm_Shown;
        FormClosing += ConversionForm_FormClosing;
    }

    private async void ConversionForm_Shown(object? sender, EventArgs eventArgs)
    {
        _revealTimer.Start();
        var progress = new Progress<ConversionUpdate>(update =>
        {
            if (_finished || update.IsComplete)
            {
                return;
            }

            _statusLabel.Text = $"File {update.Index + 1} of {update.Total} · {update.FileName}";
            if (update.Fraction is { } fraction)
            {
                _progressBar.Style = ProgressBarStyle.Continuous;
                _progressBar.MarqueeAnimationSpeed = 0;
                _progressBar.Value = Math.Clamp((int)Math.Round(fraction * 100), 0, 100);
            }
            else
            {
                _progressBar.Style = ProgressBarStyle.Marquee;
                _progressBar.MarqueeAnimationSpeed = 24;
            }
        });

        try
        {
            var result = await new ConversionEngine().RunAsync(_job, progress, _cancellation.Token, OriginalFiles.Enabled);
            if (result.Failures.Count == 0 && result.Skipped.Count == 0 && !result.WasCanceled)
            {
                _finished = true;
                _revealTimer.Stop();
                Close();
                return;
            }

            ShowResult(result);
            RevealWindow();
        }
        catch (OperationCanceledException)
        {
            ShowResult(new ConversionRunResult(Array.Empty<string>(), Array.Empty<ConversionFailure>(), true));
            RevealWindow();
        }
        catch (Exception exception)
        {
            ShowResult(new ConversionRunResult(Array.Empty<string>(), [new ConversionFailure("Conversion", exception.Message)], false));
            RevealWindow();
        }
    }

    private void CancelButton_Click(object? sender, EventArgs eventArgs)
    {
        if (_finished)
        {
            Close();
            return;
        }

        _cancelButton.Enabled = false;
        _cancelButton.Text = "Cancelling…";
        _statusLabel.Text = "Cancelling the current file…";
        _cancellation.Cancel();
    }

    private void ConversionForm_FormClosing(object? sender, FormClosingEventArgs eventArgs)
    {
        if (_finished)
        {
            return;
        }

        eventArgs.Cancel = true;
        _cancelButton.Enabled = false;
        _cancelButton.Text = "Cancelling…";
        _statusLabel.Text = "Cancelling the current file…";
        _cancellation.Cancel();
    }

    private void ShowResult(ConversionRunResult result)
    {
        _finished = true;
        _progressBar.Style = ProgressBarStyle.Continuous;
        _progressBar.MarqueeAnimationSpeed = 0;
        _progressBar.Value = 100;
        _cancelButton.Enabled = true;
        _cancelButton.Text = "Close";

        var lines = new List<string>();
        lines.AddRange(result.Outputs.Select(output => $"Created  {Path.GetFileName(output)}"));
        lines.AddRange(result.Skipped.Select(file => $"Skipped  {file} — compression did not make it smaller."));
        lines.AddRange(result.Failures.Select(failure => $"Failed  {failure.FileName}: {failure.Message}"));
        if (result.WasCanceled)
        {
            lines.Add("Cancelled. Completed files were kept.");
        }

        if (lines.Count == 0)
        {
            lines.Add("No files were converted.");
        }

        _resultsBox.Lines = lines.ToArray();
        _statusLabel.Text = result.WasCanceled
            ? $"Cancelled after {result.Outputs.Count} file(s) completed."
            : _job.IsCompression ? $"Compressed {result.Outputs.Count} · Skipped {result.Skipped.Count} · Failed {result.Failures.Count}"
            : result.Failures.Count == 0
                ? $"Converted {result.Outputs.Count} file(s)."
                : $"Converted {result.Outputs.Count} file(s), with {result.Failures.Count} failure(s).";
    }

    private void RevealWindow()
    {
        _revealTimer.Stop();
        ShowInTaskbar = true;
        Opacity = 1;
    }

    protected override void OnFormClosed(FormClosedEventArgs eventArgs)
    {
        _revealTimer.Dispose();
        _cancellation.Dispose();
        base.OnFormClosed(eventArgs);
    }
}
