// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.App.ViewModels;
using BerthPaisa.App.ViewModels.Accounts;
using BerthPaisa.App.ViewModels.Dashboard;
using BerthPaisa.App.ViewModels.Settings;
using BerthPaisa.App.ViewModels.Shell;
using BerthPaisa.App.ViewModels.Start;
using BerthPaisa.App.ViewModels.Transactions;
using BerthPaisa.App.Views.Accounts;
using BerthPaisa.App.Views.Common;
using BerthPaisa.App.Views.Dashboard;
using BerthPaisa.App.Views.Settings;
using BerthPaisa.App.Views.Shell;
using BerthPaisa.App.Views.Start;
using BerthPaisa.App.Views.Transactions;

namespace BerthPaisa.App;

internal static class ViewRegistry
{
    public static void RegisterAll()
    {
        ViewLocator.Register<LockingPlaceholderViewModel, Avalonia.Controls.Panel>();
        ViewLocator.Register<WelcomeViewModel, WelcomeView>();
        ViewLocator.Register<CreateWorkspaceViewModel, CreateWorkspaceView>();
        ViewLocator.Register<RecoveryKeyViewModel, RecoveryKeyView>();
        ViewLocator.Register<HelloSetupViewModel, HelloSetupView>();
        ViewLocator.Register<LockViewModel, LockView>();
        ViewLocator.Register<RecoveryUnlockViewModel, RecoveryUnlockView>();
        ViewLocator.Register<DemoWorkspaceViewModel, DemoWorkspaceView>();
        ViewLocator.Register<RestoreBackupViewModel, RestoreBackupView>();
        ViewLocator.Register<ShellViewModel, ShellView>();
        ViewLocator.Register<TopBarViewModel, TopBarView>();
        ViewLocator.Register<CommandPaletteViewModel, CommandPaletteView>();

        ViewLocator.Register<DashboardViewModel, DashboardView>();
        ViewLocator.Register<AccountsViewModel, AccountsView>();
        ViewLocator.Register<AccountEditorDialog, AccountEditorDialogView>();
        ViewLocator.Register<TransactionsViewModel, TransactionsView>();
        ViewLocator.Register<RecordReimbursementDialog, RecordReimbursementDialogView>();
        ViewLocator.Register<PickCategoryDialog, PickCategoryDialogView>();

        ViewLocator.Register<ViewModels.Budgets.BudgetsViewModel, Views.Budgets.BudgetsView>();
        ViewLocator.Register<ViewModels.Budgets.BudgetEditorDialog, Views.Budgets.BudgetEditorDialogView>();
        ViewLocator.Register<ViewModels.CashFlow.CashFlowViewModel, Views.CashFlow.CashFlowView>();
        ViewLocator.Register<ViewModels.CashFlow.ScheduleEditorDialog, Views.CashFlow.ScheduleEditorDialogView>();
        ViewLocator.Register<ViewModels.CashFlow.RecordOccurrenceDialog, Views.CashFlow.RecordOccurrenceDialogView>();
        ViewLocator.Register<ViewModels.Goals.GoalsViewModel, Views.Goals.GoalsView>();
        ViewLocator.Register<ViewModels.Goals.GoalEditorDialog, Views.Goals.GoalEditorDialogView>();
        ViewLocator.Register<ViewModels.Goals.ContributionDialog, Views.Goals.ContributionDialogView>();
        ViewLocator.Register<ViewModels.Goals.GoalHistoryDialog, Views.Goals.GoalHistoryDialogView>();

        ViewLocator.Register<ViewModels.Debt.CreditCardsViewModel, Views.Debt.CreditCardsView>();
        ViewLocator.Register<ViewModels.Debt.CardTermsDialog, Views.Debt.CardTermsDialogView>();
        ViewLocator.Register<ViewModels.Debt.BenefitDialog, Views.Debt.BenefitDialogView>();
        ViewLocator.Register<ViewModels.Debt.OfferComparisonDialog, Views.Debt.OfferComparisonDialogView>();
        ViewLocator.Register<ViewModels.Debt.LoansViewModel, Views.Debt.LoansView>();
        ViewLocator.Register<ViewModels.Debt.LoanTermsDialog, Views.Debt.LoanTermsDialogView>();
        ViewLocator.Register<ViewModels.Debt.LoanPaymentDialog, Views.Debt.LoanPaymentDialogView>();

        ViewLocator.Register<ViewModels.Investments.InvestmentsViewModel, Views.Investments.InvestmentsView>();
        ViewLocator.Register<ViewModels.Investments.InvestmentTxnDialog, Views.Investments.InvestmentTxnDialogView>();
        ViewLocator.Register<ViewModels.Investments.SecurityDialog, Views.Investments.SecurityDialogView>();
        ViewLocator.Register<ViewModels.Investments.PriceDialog, Views.Investments.PriceDialogView>();
        ViewLocator.Register<ViewModels.Scenarios.ScenariosViewModel, Views.Scenarios.ScenariosView>();
        ViewLocator.Register<ViewModels.Scenarios.LifeEventDialog, Views.Scenarios.LifeEventDialogView>();
        ViewLocator.Register<ViewModels.Scenarios.ApplyScenarioDialog, Views.Scenarios.ApplyScenarioDialogView>();

        ViewLocator.Register<ViewModels.Data.SpreadsheetsViewModel, Views.Data.SpreadsheetsView>();
        ViewLocator.Register<ViewModels.Data.DocumentsViewModel, Views.Data.DocumentsView>();
        ViewLocator.Register<ViewModels.Data.DocumentDialog, Views.Data.DocumentDialogView>();
        ViewLocator.Register<ViewModels.Reports.ReportsViewModel, Views.Reports.ReportsView>();

        ViewLocator.Register<SettingsViewModel, SettingsView>();
        ViewLocator.Register<ChangePasswordDialog, ChangePasswordDialogView>();
        ViewLocator.Register<ShowRecoveryKeyDialog, ShowRecoveryKeyDialogView>();
        ViewLocator.Register<BackupPasswordDialog, BackupPasswordDialogView>();
        ViewLocator.Register<RestoreIntoWorkspaceDialog, RestoreIntoWorkspaceDialogView>();
        ViewLocator.Register<DiagnosticsPreviewDialog, DiagnosticsPreviewDialogView>();
        ViewLocator.Register<ConfirmDialog, ConfirmDialogView>();
        ViewLocator.Register<TextPromptDialog, TextPromptDialogView>();
    }
}
