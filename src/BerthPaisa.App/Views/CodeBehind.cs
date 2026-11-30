// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace BerthPaisa.App.Views.Shell
{
    public partial class ShellView : UserControl
    {
        public ShellView()
        {
            InitializeComponent();
            // macOS draws its close/minimise/zoom buttons at the top-left of the extended title area; keep the brand row below them.
            if (OperatingSystem.IsMacOS()) BrandRow.Margin = new Avalonia.Thickness(14, 26, 8, 0);
        }
    }
    public partial class TopBarView : UserControl { public TopBarView() => InitializeComponent(); }

    public partial class CommandPaletteView : UserControl
    {
        public CommandPaletteView()
        {
            InitializeComponent();
            QueryBox.KeyDown += (_, e) =>
            {
                if (DataContext is not ViewModels.Shell.CommandPaletteViewModel vm) return;
                switch (e.Key)
                {
                    case Avalonia.Input.Key.Down: vm.Move(1); e.Handled = true; break;
                    case Avalonia.Input.Key.Up: vm.Move(-1); e.Handled = true; break;
                    case Avalonia.Input.Key.Enter: vm.RunCommand.Execute(null); e.Handled = true; break;
                }
            };
            ResultsList.DoubleTapped += (_, _) => (DataContext as ViewModels.Shell.CommandPaletteViewModel)?.RunCommand.Execute(null);
            ResultsList.KeyDown += (_, e) =>
            {
                if (e.Key == Avalonia.Input.Key.Enter) { (DataContext as ViewModels.Shell.CommandPaletteViewModel)?.RunCommand.Execute(null); e.Handled = true; }
            };
        }

        protected override void OnLoaded(RoutedEventArgs e)
        {
            base.OnLoaded(e);
            QueryBox.Focus();
            QueryBox.CaretIndex = QueryBox.Text?.Length ?? 0;
        }
    }
}

namespace BerthPaisa.App.Views.Settings
{
    public partial class SettingsView : UserControl { public SettingsView() => InitializeComponent(); }
    public partial class ChangePasswordDialogView : UserControl { public ChangePasswordDialogView() => InitializeComponent(); }
    public partial class ShowRecoveryKeyDialogView : UserControl { public ShowRecoveryKeyDialogView() => InitializeComponent(); }
    public partial class BackupPasswordDialogView : UserControl { public BackupPasswordDialogView() => InitializeComponent(); }
    public partial class RestoreIntoWorkspaceDialogView : UserControl { public RestoreIntoWorkspaceDialogView() => InitializeComponent(); }
    public partial class DiagnosticsPreviewDialogView : UserControl { public DiagnosticsPreviewDialogView() => InitializeComponent(); }
}

namespace BerthPaisa.App.Views.Common
{
    public partial class ConfirmDialogView : UserControl { public ConfirmDialogView() => InitializeComponent(); }
    public partial class TextPromptDialogView : UserControl { public TextPromptDialogView() => InitializeComponent(); }
}

namespace BerthPaisa.App.Views.Dashboard
{
    public partial class DashboardView : UserControl { public DashboardView() => InitializeComponent(); }
}

namespace BerthPaisa.App.Views.Budgets
{
    public partial class BudgetsView : UserControl { public BudgetsView() => InitializeComponent(); }
    public partial class BudgetEditorDialogView : UserControl { public BudgetEditorDialogView() => InitializeComponent(); }
}

namespace BerthPaisa.App.Views.CashFlow
{
    public partial class CashFlowView : UserControl { public CashFlowView() => InitializeComponent(); }
    public partial class ScheduleEditorDialogView : UserControl { public ScheduleEditorDialogView() => InitializeComponent(); }
    public partial class RecordOccurrenceDialogView : UserControl { public RecordOccurrenceDialogView() => InitializeComponent(); }
}

namespace BerthPaisa.App.Views.Goals
{
    public partial class GoalsView : UserControl { public GoalsView() => InitializeComponent(); }
    public partial class GoalEditorDialogView : UserControl { public GoalEditorDialogView() => InitializeComponent(); }
    public partial class ContributionDialogView : UserControl { public ContributionDialogView() => InitializeComponent(); }
    public partial class GoalHistoryDialogView : UserControl { public GoalHistoryDialogView() => InitializeComponent(); }
}

namespace BerthPaisa.App.Views.Debt
{
    public partial class CreditCardsView : UserControl { public CreditCardsView() => InitializeComponent(); }
    public partial class CardTermsDialogView : UserControl { public CardTermsDialogView() => InitializeComponent(); }
    public partial class BenefitDialogView : UserControl { public BenefitDialogView() => InitializeComponent(); }
    public partial class OfferComparisonDialogView : UserControl { public OfferComparisonDialogView() => InitializeComponent(); }
    public partial class LoansView : UserControl { public LoansView() => InitializeComponent(); }
    public partial class LoanTermsDialogView : UserControl { public LoanTermsDialogView() => InitializeComponent(); }
    public partial class LoanPaymentDialogView : UserControl { public LoanPaymentDialogView() => InitializeComponent(); }
}

namespace BerthPaisa.App.Views.Investments
{
    public partial class InvestmentsView : UserControl { public InvestmentsView() => InitializeComponent(); }
    public partial class InvestmentTxnDialogView : UserControl { public InvestmentTxnDialogView() => InitializeComponent(); }
    public partial class SecurityDialogView : UserControl { public SecurityDialogView() => InitializeComponent(); }
    public partial class PriceDialogView : UserControl { public PriceDialogView() => InitializeComponent(); }
}

namespace BerthPaisa.App.Views.Scenarios
{
    public partial class ScenariosView : UserControl { public ScenariosView() => InitializeComponent(); }
    public partial class LifeEventDialogView : UserControl { public LifeEventDialogView() => InitializeComponent(); }
    public partial class ApplyScenarioDialogView : UserControl { public ApplyScenarioDialogView() => InitializeComponent(); }
}

namespace BerthPaisa.App.Views.Data
{
    public partial class SpreadsheetsView : UserControl { public SpreadsheetsView() => InitializeComponent(); }
    public partial class DocumentsView : UserControl { public DocumentsView() => InitializeComponent(); }
    public partial class DocumentDialogView : UserControl { public DocumentDialogView() => InitializeComponent(); }
}

namespace BerthPaisa.App.Views.Reports
{
    public partial class ReportsView : UserControl { public ReportsView() => InitializeComponent(); }
}

namespace BerthPaisa.App.Views.Accounts
{
    public partial class AccountsView : UserControl { public AccountsView() => InitializeComponent(); }
    public partial class AccountEditorDialogView : UserControl { public AccountEditorDialogView() => InitializeComponent(); }
}

namespace BerthPaisa.App.Views.Transactions
{
    using BerthPaisa.App.ViewModels.Transactions;

    public partial class TransactionsView : UserControl
    {
        public TransactionsView()
        {
            InitializeComponent();
            // Narrow table (small window or inspector open): switch rows to the compact two-line layout.
            TableCard.SizeChanged += (_, e) =>
            {
                if (DataContext is TransactionsViewModel vm) vm.Compact = e.NewSize.Width < 760;
            };
            RowsList.SelectionChanged += (_, _) =>
            {
                if (DataContext is not TransactionsViewModel vm) return;
                vm.SelectedItems.Clear();
                foreach (var item in RowsList.SelectedItems ?? Array.Empty<object>()) vm.SelectedItems.Add(item!);
                vm.OnSelectionChanged();
            };
        }
    }

    public partial class TransactionEditorView : UserControl
    {
        public TransactionEditorView() => InitializeComponent();

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            if (DataContext is TransactionEditorViewModel { IsNew: true })
                Avalonia.Threading.Dispatcher.UIThread.Post(() => AmountBox.Focus());
        }
    }

    public partial class SharedView : UserControl { public SharedView() => InitializeComponent(); }
    public partial class RecordReimbursementDialogView : UserControl { public RecordReimbursementDialogView() => InitializeComponent(); }
    public partial class PickCategoryDialogView : UserControl { public PickCategoryDialogView() => InitializeComponent(); }
}
