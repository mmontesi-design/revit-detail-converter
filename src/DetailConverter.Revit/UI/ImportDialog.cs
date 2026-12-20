using System.Drawing;
using System.Windows.Forms;
using DetailConverter.Core.Pdf;

namespace DetailConverter.Revit.UI;

/// <summary>Import options dialog. Built in code to keep the add-in free of XAML for now.</summary>
public sealed class ImportDialog : Form
{
    private static readonly int[] Scales = { 1, 2, 5, 10, 20, 25, 50 };

    private readonly TextBox _path = new() { Width = 360 };
    private readonly NumericUpDown _page = new() { Minimum = 1, Maximum = 999, Width = 60 };
    private readonly Label _pageInfo = new() { AutoSize = true, ForeColor = SystemColors.GrayText };
    private readonly ComboBox _scale = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80 };
    private readonly CheckBox _useCrop = new() { Text = "Only this area of the page (mm from the lower-left corner):", AutoSize = true };
    private readonly NumericUpDown _cropX = MmBox();
    private readonly NumericUpDown _cropY = MmBox();
    private readonly NumericUpDown _cropW = MmBox();
    private readonly NumericUpDown _cropH = MmBox();
    private readonly CheckBox _lines = new() { Text = "Lines", AutoSize = true };
    private readonly CheckBox _fills = new() { Text = "Solid fills (filled regions)", AutoSize = true };
    private readonly CheckBox _texts = new() { Text = "Texts (text notes)", AutoSize = true };
    private readonly CheckBox _dashes = new() { Text = "Rebuild dashed lines split into pieces", AutoSize = true };
    private readonly CheckBox _hatches = new() { Text = "Recognise hatches (filled regions with pattern)", AutoSize = true };
    private readonly CheckBox _insulation = new() { Text = "Cross-hatched bands as insulation", AutoSize = true };
    private readonly RadioButton _newView = new() { Text = "New drafting view", AutoSize = true };
    private readonly RadioButton _activeView = new() { Text = "Active view", AutoSize = true };

    public ImportSettings Settings { get; }

    public ImportDialog(ImportSettings settings, bool activeViewAllowed)
    {
        Settings = settings;
        Text = "Import PDF Detail";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        Font = new Font("Segoe UI", 9f);

        foreach (var s in Scales) _scale.Items.Add($"1:{s}");

        var layout = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Fill };

        var browse = new Button { Text = "Browse…", AutoSize = true };
        browse.Click += (_, _) => Browse();
        layout.Controls.Add(Row(new Label { Text = "PDF file:", AutoSize = true, Anchor = AnchorStyles.Left }, _path, browse));
        layout.Controls.Add(Row(new Label { Text = "Page:", AutoSize = true }, _page, _pageInfo));
        layout.Controls.Add(Row(new Label { Text = "Detail scale:", AutoSize = true }, _scale,
            new Label { Text = "(scale of the drawing in the PDF; also used for the new view)", AutoSize = true, ForeColor = SystemColors.GrayText }));

        layout.Controls.Add(_useCrop);
        layout.Controls.Add(Row(new Label { Text = "X", AutoSize = true }, _cropX, new Label { Text = "Y", AutoSize = true }, _cropY,
            new Label { Text = "Width", AutoSize = true }, _cropW, new Label { Text = "Height", AutoSize = true }, _cropH));

        var what = new GroupBox { Text = "Import", AutoSize = true, Padding = new Padding(8) };
        var whatFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill };
        whatFlow.Controls.AddRange(new Control[] { _lines, _fills, _texts, _dashes, _hatches, _insulation });
        what.Controls.Add(whatFlow);
        layout.Controls.Add(what);

        var target = new GroupBox { Text = "Place in", AutoSize = true, Padding = new Padding(8) };
        var targetFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill };
        targetFlow.Controls.AddRange(new Control[] { _newView, _activeView });
        target.Controls.Add(targetFlow);
        layout.Controls.Add(target);

        var ok = new Button { Text = "Import", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        ok.Click += (_, e) => { if (!ValidateInput(out var msg)) { MessageBox.Show(this, msg, Text); DialogResult = DialogResult.None; } };
        layout.Controls.Add(Row(ok, cancel));
        AcceptButton = ok;
        CancelButton = cancel;
        Controls.Add(layout);

        // Load values.
        _path.Text = settings.PdfPath;
        _page.Value = Math.Max(1, settings.Page);
        _scale.SelectedIndex = Math.Max(0, Array.IndexOf(Scales, settings.Scale));
        _useCrop.Checked = settings.UseCrop;
        _cropX.Value = (decimal)settings.CropX;
        _cropY.Value = (decimal)settings.CropY;
        _cropW.Value = (decimal)settings.CropWidth;
        _cropH.Value = (decimal)settings.CropHeight;
        _lines.Checked = settings.ImportLines;
        _fills.Checked = settings.ImportFills;
        _texts.Checked = settings.ImportTexts;
        _dashes.Checked = settings.RebuildDashes;
        _hatches.Checked = settings.RecognizeHatches;
        _insulation.Checked = settings.InsulationFromBands;
        _hatches.CheckedChanged += (_, _) => _insulation.Enabled = _hatches.Checked;
        _insulation.Enabled = _hatches.Checked;
        _activeView.Enabled = activeViewAllowed;
        _newView.Checked = settings.NewDraftingView || !activeViewAllowed;
        _activeView.Checked = !_newView.Checked;

        _useCrop.CheckedChanged += (_, _) => UpdateCropEnabled();
        _path.TextChanged += (_, _) => UpdatePageInfo();
        _page.ValueChanged += (_, _) => UpdatePageInfo();
        UpdateCropEnabled();
        UpdatePageInfo();

        FormClosing += (_, e) => { if (DialogResult == DialogResult.OK) Store(); };
    }

    private static NumericUpDown MmBox() => new() { Minimum = 0, Maximum = 5000, DecimalPlaces = 1, Width = 70 };

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0, 4, 0, 4) };
        foreach (var c in controls)
        {
            c.Anchor = AnchorStyles.Left;
            if (c is Label) c.Margin = new Padding(3, 6, 3, 0);
            row.Controls.Add(c);
        }
        return row;
    }

    private void Browse()
    {
        using var dlg = new OpenFileDialog { Filter = "PDF files (*.pdf)|*.pdf", Title = "Choose a vector PDF detail" };
        if (File.Exists(_path.Text)) dlg.InitialDirectory = Path.GetDirectoryName(_path.Text);
        if (dlg.ShowDialog(this) == DialogResult.OK) _path.Text = dlg.FileName;
    }

    private void UpdateCropEnabled()
    {
        foreach (var c in new[] { _cropX, _cropY, _cropW, _cropH }) c.Enabled = _useCrop.Checked;
    }

    private void UpdatePageInfo()
    {
        if (!File.Exists(_path.Text)) { _pageInfo.Text = ""; return; }
        try
        {
            var (w, h, count) = PdfVectorReader.GetPageInfo(_path.Text, (int)_page.Value);
            _page.Maximum = Math.Max(1, count);
            _pageInfo.Text = $"of {count}  –  page size {w:0} × {h:0} mm";
        }
        catch (Exception ex)
        {
            _pageInfo.Text = "Cannot read PDF: " + ex.Message;
        }
    }

    private bool ValidateInput(out string message)
    {
        message = "";
        if (!File.Exists(_path.Text)) { message = "Choose an existing PDF file."; return false; }
        if (!_lines.Checked && !_fills.Checked && !_texts.Checked) { message = "Choose at least one thing to import."; return false; }
        if (_useCrop.Checked && (_cropW.Value <= 0 || _cropH.Value <= 0)) { message = "The area needs a width and a height."; return false; }
        return true;
    }

    private void Store()
    {
        Settings.PdfPath = _path.Text;
        Settings.Page = (int)_page.Value;
        Settings.Scale = Scales[Math.Max(0, _scale.SelectedIndex)];
        Settings.UseCrop = _useCrop.Checked;
        Settings.CropX = (double)_cropX.Value;
        Settings.CropY = (double)_cropY.Value;
        Settings.CropWidth = (double)_cropW.Value;
        Settings.CropHeight = (double)_cropH.Value;
        Settings.ImportLines = _lines.Checked;
        Settings.ImportFills = _fills.Checked;
        Settings.ImportTexts = _texts.Checked;
        Settings.RebuildDashes = _dashes.Checked;
        Settings.RecognizeHatches = _hatches.Checked;
        Settings.InsulationFromBands = _insulation.Checked;
        Settings.NewDraftingView = _newView.Checked;
    }
}
