using FabrikaVerimlilik.Services;

namespace FabrikaVerimlilik.Models.ViewModels;

// Portal dışındaki ekranların view model'leri.

public sealed record LoginViewModel(string? ReturnUrl = null, string? Error = null);

public sealed record ChangePasswordViewModel(bool Forced, List<string> Errors);

public sealed record ErrorViewModel(int Code, string Title, string Message, string RequestId);

public sealed record ReportsViewModel(ShiftReport Report, double OeeTarget, AnalyticsReport Analytics);

public sealed record UsersViewModel(List<UserListItem> Users, List<EmployeeOption> Employees);

public sealed record UserEditViewModel(UserListItem User, List<EmployeeOption> Employees);
