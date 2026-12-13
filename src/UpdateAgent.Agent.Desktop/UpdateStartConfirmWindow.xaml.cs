using System.Windows;
using UpdateAgent.Shared.Models;

namespace UpdateAgent.Agent.Desktop;

/// <summary>
/// 업데이트 시작 전용 확인 창. 저장된 설정 요약과 컴퓨터 복구 프로그램 확인만 표시한다.
/// 범위/동작 설정은 '업데이트 설정' 창에서 미리 정해 둔다.
/// </summary>
public partial class UpdateStartConfirmWindow : Window
{
    private readonly bool _recoveryCheckRequired;

    /// <summary>복구 프로그램 확인이 필요 없으면(설정에서 끔) 확인한 것으로 봅니다.</summary>
    public bool MaestroConfirmed => !_recoveryCheckRequired || MaestroCheck.IsChecked == true;

    public UpdateStartConfirmWindow(ManualUpdateOptions effectiveOptions, bool recoveryCheckRequired)
    {
        InitializeComponent();
        _recoveryCheckRequired = recoveryCheckRequired;
        SummaryText.Text = "적용 설정: " + MainWindow.DescribeOptions(effectiveOptions);
        MaestroGroup.Visibility = recoveryCheckRequired ? Visibility.Visible : Visibility.Collapsed;
        RecoverySkippedText.Visibility = recoveryCheckRequired ? Visibility.Collapsed : Visibility.Visible;
        MaestroCheck.Checked += (_, _) => ValidationText.Text = "";
    }

    private void StartButton_Click(object sender, RoutedEventArgs e)
    {
        if (_recoveryCheckRequired && MaestroCheck.IsChecked != true)
        {
            ValidationText.Text = "Maestro 복원 보호를 수동 복구/해제로 전환하고 확인해야 합니다.";
            return;
        }

        DialogResult = true;
        Close();
    }
}
