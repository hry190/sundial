using System.Windows;

namespace TimeRail;

/// <summary>单行文本输入小窗（新建/重命名分类等）。</summary>
public partial class InputDialog : Window
{
    private InputDialog()
    {
        InitializeComponent();
        DarkTitle.Enable(this);
    }

    public static string? Show(Window owner, string title, string prompt, string initial = "")
    {
        var dlg = new InputDialog { Owner = owner, Title = title };
        dlg.PromptText.Text = prompt;
        dlg.InputBox.Text = initial;
        dlg.Loaded += (_, _) =>
        {
            dlg.InputBox.Focus();
            dlg.InputBox.SelectAll();
        };
        return dlg.ShowDialog() == true ? dlg.InputBox.Text.Trim() : null;
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
