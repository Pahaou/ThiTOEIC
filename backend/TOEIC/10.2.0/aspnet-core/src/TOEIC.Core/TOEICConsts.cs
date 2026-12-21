using System;
using TOEIC.Configuration;

namespace TOEIC;

public class TOEICConsts
{
    public const string LocalizationSourceName = "TOEIC";

    public const string ConnectionStringName = "Default";

    public const bool MultiTenancyEnabled = false;


    /// <summary>Giá trị giữ chỗ trong appsettings; app từ chối chạy nếu bí mật còn giá trị này.</summary>
    public const string SecretPlaceholder = "CHANGE_ME_IN_USER_SECRETS";

    /// <summary>
    /// Pass phrase cho SimpleStringCipher, đọc từ cấu hình "App:PassPhrase":
    /// User Secrets (dotnet user-secrets, dùng chung UserSecretsId với Web.Host/Web.Mvc) hoặc biến môi trường App__PassPhrase.
    /// </summary>
    public static string DefaultPassPhrase =>
        RequireSecret(AppConfigurations.Get(AppContext.BaseDirectory, addUserSecrets: true)["App:PassPhrase"], "App:PassPhrase");

    public static string RequireSecret(string value, string key)
    {
        if (string.IsNullOrWhiteSpace(value) || value == SecretPlaceholder)
            throw new InvalidOperationException(
                $"Thiếu cấu hình bí mật '{key}'. Đặt bằng: dotnet user-secrets set \"{key}\" \"<giá trị>\" --project src/TOEIC.Web.Host, " +
                $"hoặc biến môi trường {key.Replace(":", "__")}.");
        return value;
    }
}
