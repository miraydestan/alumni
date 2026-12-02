namespace Alumni.Models.Admin;

public class AdminMailTestViewModel
{
    public string AdministratorName { get; set; } = string.Empty;
    public string RecipientEmail { get; set; } = string.Empty;
    public bool HasValidRecipientEmail { get; set; }
}
