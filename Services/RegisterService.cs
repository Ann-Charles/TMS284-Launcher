using System;
using System.Collections.Generic;
using System.Net.Mail;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;

namespace v232.Launcher.WPF.Services
{
    public class RegisterService
    {
        public Dictionary<int, string> SignUpInputMessages = new Dictionary<int, string>
        {
            { 1, "用户名只能包含字母和数字，长度需在 3 - 24 位之间。" },
            { 2, "密码只能包含字母和数字，长度需在 8 - 32 位之间。" },
            { 3, "两次输入的密码不一致，请重试。" },
            { 4, "二级密码必须是 4 - 16 位字母或数字（英文、数字均可）。" },
            { 10, "二级密码格式无效。" },
            { 20, "请更换用户名。" },
            { 21, "请更换密码。" },
            { 22, "请更换二级密码。" }
        };

        /// <summary>
        /// Validates sign up input
        /// Returns 0 if valid, error code otherwise
        /// </summary>
        public int HandleSignUpInput(string username, string password, string confirmPassword, string pin)
        {
            if (username.Length < 3 || username.Length > 24 || !IsAlphaNumeric(username))
                return 1;
            else if (password.Length < 8 || password.Length > 32 || !IsValidPassword(password))
                return 2;
            else if (password != confirmPassword)
                return 3;
            else if (string.IsNullOrEmpty(pin) || !Regex.IsMatch(pin, "^[A-Za-z0-9]{4,16}$"))
                return 4;

            // 用户名 / 密码已由上面的正则限定为 ASCII 字母数字，不可能含注入字符，
            // 故不再做关键词检查（否则 insert123 / drop2024 这类合法密码会被误判为注入）。
            return 0;
        }

        /// <summary>
        /// Gets error message for validation code
        /// </summary>
        public string GetErrorMessage(int code)
        {
            return SignUpInputMessages.ContainsKey(code) ? SignUpInputMessages[code] : "未知错误";
        }

        private bool IsAlphaNumeric(string input)
        {
            return Regex.IsMatch(input, "^[a-zA-Z0-9]+$");
        }

        private bool IsValidPassword(string input)
        {
            // 与服务端 AccountCredentials.PASSWORD 完全一致：仅 ASCII 字母数字，8-32 位（服务端不接受特殊字符）。
            return Regex.IsMatch(input, "^[a-zA-Z0-9]{8,32}$");
        }

        public bool IsValidEmail(string emailaddress)
        {
            try
            {
                if (!Regex.IsMatch(emailaddress, @"^[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,4}$"))
                    return false;

                MailAddress mailAddress = new MailAddress(emailaddress);
                return true;
            }
            catch (FormatException)
            {
                return false;
            }
        }

        private bool IsSafeFromSqlInjection(string input)
        {
            string lowercaseInput = input.ToLower();
            string[] sqlKeywords = { "select", "update", "delete", "drop", "alter", "insert", "union", "exec" };

            foreach (string keyword in sqlKeywords)
            {
                if (lowercaseInput.Contains(keyword))
                    return false;
            }

            if (input.Contains(";"))
                return false;

            string[] commentSequences = { "--", "/*", "*/" };

            foreach (string sequence in commentSequences)
            {
                if (input.Contains(sequence))
                    return false;
            }

            return true;
        }

        /// <summary>
        /// Creates account via server
        /// </summary>
        public async Task<(bool success, string message, string recoveryCode)> CreateAccount(string username, string password, string pin, Client client)
        {
            var (code, recoveryCode) = await Handlers.SendAccountCreateRequest(username, password, pin, client);

            switch (code)
            {
                case 0:
                    return (true, "账号创建成功！\n\n二级密码：" + pin + "\n进入游戏时需输入该二级密码，请务必牢记。", recoveryCode);
                case 1:
                    return (false, "该用户名已被占用！", null);
                case 2:
                    return (false, "输入无效：\n· 用户名须为 3-24 位字母或数字（不可含符号、空格、中文）\n· 密码须为 8-32 位字母或数字（不可含符号）", null);
                case 4:
                    return (false, "二级密码无效：必须是 4-16 位字母或数字（英文、数字均可）。", null);
                case 5:
                    return (false, "服务器未就绪，无法注册，请稍后再试。", null);
                case 6:
                    return (false, "请求过于频繁，请稍后再试。", null);
                case 3:
                default:
                    return (false, "未知错误：客户端与服务器版本不匹配。", null);
            }
        }
    }
}
