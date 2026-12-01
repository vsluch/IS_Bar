using System;
using System.Windows;
using Npgsql;


namespace IS_Bar
{
    public partial class LoginWindow : Window
    {
        public int AuthenticatedUserId { get; private set; }

        public LoginWindow()
        {
            InitializeComponent();
        }

        private async void BtnLogin_Click(object sender, RoutedEventArgs e)
        {
            string login = txtLogin.Text.Trim();
            string password = txtPassword.Password;

            try
            {
                await using var connection = new NpgsqlConnection(App.ConnectionString);
                await connection.OpenAsync();

                string sql = """
                    SELECT id, password_hash
                    FROM users
                    WHERE login=@login
                    """;

                await using var command = new NpgsqlCommand(sql, connection);
                command.Parameters.AddWithValue("login", login);

                await using var reader = await command.ExecuteReaderAsync();
                if(await reader.ReadAsync())
                {
                    int userId = reader.GetInt32(0);
                    string hash = reader.GetString(1);

                    if(BCrypt.Net.BCrypt.Verify(password, hash))
                    {
                        AuthenticatedUserId = userId;
                        DialogResult = true;
                        return;
                    }
                }
                txtError.Text = "Неверный логин или пароль";

            }
            catch(Exception ex)
            {
                txtError.Text = "Ошибка подключения к БД";
            }


        }

        private void BtnCansel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
