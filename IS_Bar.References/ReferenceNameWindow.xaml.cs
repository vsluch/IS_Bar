using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Npgsql;

namespace IS_Bar.References;

public partial class ReferenceNameWindow : Window
{
    private readonly Func<string, Task<ReferenceRow?>> _saveAsync;
    private readonly ReferenceDefinition _reference;
    private readonly bool _isEditing;
    private bool _isSaving;

    public ReferenceRow? SavedRow { get; private set; }

    internal ReferenceNameWindow(
        ReferenceDefinition reference,
        Func<string, Task<ReferenceRow?>> saveAsync,
        ReferenceRow? row = null)
    {
        _reference = reference;
        _saveAsync = saveAsync;
        _isEditing = row is not null;
        InitializeComponent();

        Title = row is null
            ? $"{reference.Title} — добавление"
            : $"{reference.Title} — изменение";

        NameLabel.Content = $"_{reference.NameHeader}";
        NameBox.Text = row?.Name ?? reference.DefaultName;

        if (row is not null)
            RecordCodeText.Text = $"Код (ID) — {row.Id}";
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_isSaving)
            return;

        string name = NameBox.Text.Trim();
        if (name.Length == 0 || name.EnumerateRunes().Count() > _reference.MaxNameLength)
        {
            ErrorText.Text = $"Введите название длиной от 1 до {_reference.MaxNameLength} символов.";
            NameBox.Focus();
            return;
        }

        ErrorText.Text = "";
        _isSaving = true;
        Form.IsEnabled = false;

        try
        {
            SavedRow = await _saveAsync(name);

            if (SavedRow is null)
            {
                ErrorText.Text = _isEditing
                    ? "Запись изменилась, была удалена или право на изменение отозвано. Откройте справочник заново."
                    : "У вас нет права на добавление записей.";
            }
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation
                                           && ex.ConstraintName == _reference.UniqueNameConstraint)
        {
            ErrorText.Text = "Запись с таким названием уже есть в справочнике.";
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            ErrorText.Text = "У роли wpf нет права сохранять записи в этой таблице.";
        }
        catch (NpgsqlException ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            ErrorText.Text = "Не удалось сохранить запись в базе данных.";
        }
        finally
        {
            _isSaving = false;
            Form.IsEnabled = true;
        }

        if (SavedRow is not null)
            DialogResult = true;
        else
            NameBox.Focus();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_isSaving)
            e.Cancel = true;
    }
}