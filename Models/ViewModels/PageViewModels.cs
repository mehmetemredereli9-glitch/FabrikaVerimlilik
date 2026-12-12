using FabrikaVerimlilik.Services;

namespace FabrikaVerimlilik.Models.ViewModels;

// Portal dışındaki ekranların view model'leri.

public sealed record LoginViewModel(string? ReturnUrl = null, string? Error = null);

public sealed record ChangePasswordViewModel(bool Forced, List<string> Errors);

public sealed record ErrorViewModel(int Code, string Title, string Message, string RequestId);

public sealed record ReportsViewModel(ShiftReport Report, double OeeTarget, AnalyticsReport Analytics);

public sealed record UsersViewModel(List<UserListItem> Users, List<EmployeeOption> Employees);

public sealed record UserEditViewModel(UserListItem User, List<EmployeeOption> Employees);

public sealed record MfaViewModel(string Ticket, string? Error = null);

public sealed record MfaSetupViewModel(bool Enabled, string? Secret, string? QrDataUri, IReadOnlyList<string>? RecoveryCodes, string? Error = null);

public sealed record SecurityEventsViewModel(IReadOnlyList<Entities.AuditLogRecord> Items, string? Type, string? Actor,
    DateOnly? From, DateOnly? To, Services.PageInfo Page);

public sealed record OperatorViewModel(IReadOnlyList<string> Lines, string? SelectedLine, IReadOnlyList<Entities.OperationTaskRecord> Recent);
