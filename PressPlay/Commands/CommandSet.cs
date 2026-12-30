using System.Collections;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using PressPlay.Common;
using PressPlay.Controls;
using PressPlay.Icons;
using PressPlay.Themes;

namespace PressPlay.Commands;

/// <summary>Everything the user can do. Menus, buttons, shortcuts and the list of keys come from here.</summary>
public sealed class CommandSet : IEnumerable<AppCommand>
{
    private readonly Dictionary<string, AppCommand> _byId = new();
    private readonly Dictionary<Shortcut, AppCommand> _byKey = new();
    private readonly List<AppCommand> _all = new();
    private readonly List<(ButtonBase Button, AppCommand Command)> _buttons = new();

    private bool _isStarted;

    /// <summary>A command failed. The text can be shown to the user.</summary>
    public event Action<string>? Failed;

    public AppCommand this[string id] => _byId[id];
    public IEnumerator<AppCommand> GetEnumerator() => _all.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public void Add(AppCommand command)
    {
        _byId.Add(command.Id, command);
        _all.Add(command);
        foreach (var key in command.Keys)
            _byKey.Add(key, command);
    }

    public void Run(string id) => Run(this[id]);

    public void Run(AppCommand command)
    {
        if (!command.CanRun)
            return;
        try
        {
            command.Run();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error($"Command {command.Id}", ex);
            Failed?.Invoke($"{command.Name}: {ex.Message}");
        }
    }

    /// <summary>Runs the command of a key press. False if the key means nothing here.</summary>
    /// <param name="where">Which commands make sense in the window that has the keyboard; all of them if it isn't said.</param>
    public bool Handle(KeyEventArgs e, Func<AppCommand, bool>? where = null)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        // The keys of the numeric pad do the same as the others.
        key = key switch { Key.Add => Key.OemPlus, Key.Subtract => Key.OemMinus, _ => key };
        var shortcut = new Shortcut(key, Keyboard.Modifiers);
        if (!_byKey.TryGetValue(shortcut, out var command) || where?.Invoke(command) == false)
            return false;
        if (BelongsTo(Keyboard.FocusedElement, shortcut))
            return false;
        if (e.IsRepeat && !command.CanRepeat)
            return true;
        Run(command);
        return true;
    }

    /// <summary>
    /// True if the control in use has its own meaning for the key: writing in a text box must never delete a
    /// clip or start playback.
    /// </summary>
    internal static bool BelongsTo(IInputElement? focused, Shortcut shortcut)
    {
        bool isPlain = shortcut.Modifiers == ModifierKeys.None, isArrow = shortcut.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End;
        return focused switch
        {
            IOwnKeys owner => owner.Owns(shortcut),
            TextBoxBase { IsReadOnly: false } or PasswordBox => shortcut.IsTyping || shortcut.IsEditing,
            NumberBox => isPlain && shortcut.Key is Key.Up or Key.Down or Key.OemMinus or Key.OemComma or Key.OemPeriod,
            MenuItem or ComboBoxItem or ComboBox { IsDropDownOpen: true } or Calendar or CalendarDayButton => shortcut.IsTyping,
            ComboBox or ListBox or ListBoxItem or Slider or RadioButton => isArrow || shortcut is { Key: Key.A, Modifiers: ModifierKeys.Control } && focused is ListBox or ListBoxItem,
            _ => false
        };
    }

    public MenuItem Entry(string id, string? name = null)
    {
        var command = this[id];
        var item = new MenuItem { Header = name ?? command.Name, InputGestureText = command.KeyText, IsEnabled = command.CanRun, IsChecked = command.IsOn?.Invoke() ?? false, ToolTip = command.Help.Length > 0 ? command.Help : null };
        Look.SetIcon(item, command.Icon);
        AutomationProperties.SetAutomationId(item, id);
        item.Click += (_, _) => Run(command);
        return item;
    }

    /// <summary>A menu whose entries are brought up to date every time it opens. "-" is a separator.</summary>
    public MenuItem Menu(string name, params object[] entries)
    {
        var menu = new MenuItem { Header = name };
        menu.Items.Add(new MenuItem());
        menu.SubmenuOpened += (_, e) =>
        {
            if (e.OriginalSource != menu)
                return;
            menu.Items.Clear();
            Fill(menu.Items, entries);
        };
        return menu;
    }

    public ContextMenu ContextMenu(params object[] entries)
    {
        var menu = new ContextMenu();
        Fill(menu.Items, entries);
        return menu;
    }

    private void Fill(ItemCollection items, IEnumerable<object> entries)
    {
        foreach (var entry in entries)
        {
            var made = entry is Func<object?> lazy ? lazy() : entry;
            switch (made)
            {
                case null: break;
                case "-":
                    if (items.Count > 0 && items[^1] is not Separator)
                        items.Add(new Separator());
                    break;
                case string id: items.Add(Entry(id)); break;
                case IEnumerable<object> several: Fill(items, several); break;
                default: items.Add(made); break;
            }
        }
        if (items.Count > 0 && items[^1] is Separator)
            items.RemoveAt(items.Count - 1);
    }

    /// <summary>Makes a button do what a command does, and look like it.</summary>
    public T Bind<T>(T button, string id, bool withIcon = true) where T : ButtonBase
    {
        var command = this[id];
        if (withIcon && Look.GetIcon(button) == IconKind.None)
            Look.SetIcon(button, command.Icon);
        button.ToolTip ??= command.Tip;
        if (AutomationProperties.GetName(button).Length == 0)
            AutomationProperties.SetName(button, command.Name);
        AutomationProperties.SetAutomationId(button, id);
        button.Click += (_, _) =>
        {
            Run(command);
            Refresh(button, command);
        };
        _buttons.Add((button, command));
        if (_isStarted)
            Refresh(button, command);
        return button;
    }

    /// <summary>Called once everything the commands work with exists.</summary>
    public void Start()
    {
        _isStarted = true;
        RefreshButtons();
    }

    /// <summary>Greys out what can't be done now.</summary>
    public void RefreshButtons()
    {
        if (!_isStarted)
            return;
        foreach (var (button, command) in _buttons)
            Refresh(button, command);
    }

    private static void Refresh(ButtonBase button, AppCommand command)
    {
        button.IsEnabled = command.CanRun;
        if (button is ToggleButton toggle && command.IsOn is { } isOn)
            toggle.IsChecked = isOn();
    }
}
