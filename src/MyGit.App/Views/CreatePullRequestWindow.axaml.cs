using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MyGit.App.Services;
using MyGit.App.ViewModels.PullRequests;

namespace MyGit.App.Views;

/// <summary>
/// The Create pull request dialog. It opens at about 75% of the main window. Inserting the commit list goes where the
/// cursor is in the description. In the "Into" finder: ↑ ↓ move, Enter picks, Esc closes, a click picks.
/// </summary>
public sealed partial class CreatePullRequestWindow : Window
{
    private const double OwnerShare = 0.75;

    private int _bodyCaret;

    public CreatePullRequestWindow()
    {
        InitializeComponent();
        TitleBarIcon.Attach(this);

        // Clicking the link takes focus from the description; remember where the cursor was.
        BodyBox.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.CaretIndexProperty)
            {
                _bodyCaret = BodyBox.CaretIndex;
            }
        };

        InsertCommitsButton.Click += (_, _) =>
        {
            if (DataContext is CreatePullRequestViewModel viewModel)
            {
                var caret = viewModel.InsertCommitList(_bodyCaret);
                BodyBox.Focus();
                BodyBox.CaretIndex = caret;
            }
        };

        BaseSearchBox.AddHandler(KeyDownEvent, OnBaseSearchKeyDown, RoutingStrategies.Tunnel);

        // Reviewers: the results show while the search box has focus (the list itself never takes focus, so a click
        // on a result still lands).
        ReviewerBox.AddHandler(KeyDownEvent, OnReviewerKeyDown, RoutingStrategies.Tunnel);
        ReviewerBox.GotFocus += (_, _) => Picker?.IsSearching = true;
        ReviewerBox.LostFocus += (_, _) => Picker?.IsSearching = false;
        ReviewerList.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if ((e.Source as Control)?.DataContext is ReviewerRow row)
            {
                Picker?.Add(row);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        ReviewerField.PointerPressed += (_, _) => ReviewerBox.Focus();
        BaseList.AddHandler(TappedEvent, (_, e) =>
        {
            if ((e.Source as Control)?.DataContext is BaseBranchRow row && DataContext is CreatePullRequestViewModel viewModel)
            {
                viewModel.ChooseBase(row);
            }
        }, RoutingStrategies.Bubble);

        Opened += (_, _) =>
        {
            SizeToOwner();

            if (DataContext is CreatePullRequestViewModel viewModel)
            {
                viewModel.Finished += Close;
                viewModel.ConfirmReplaceDescription = async () =>
                {
                    var confirm = new ConfirmWindow("Replace your description?", "The template replaces what you typed in the description.", "Replace");
                    await confirm.ShowDialog(this);
                    return confirm.Confirmed;
                };
                viewModel.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(CreatePullRequestViewModel.IsBaseFinderOpen) && viewModel.IsBaseFinderOpen)
                    {
                        Dispatcher.UIThread.Post(() => BaseSearchBox.Focus(), DispatcherPriority.Input);
                    }
                };
            }

            TitleBox.Focus();
            TitleBox.CaretIndex = TitleBox.Text?.Length ?? 0;
        };
    }

    private ReviewerPickerViewModel? Picker => (DataContext as CreatePullRequestViewModel)?.Reviewers;

    // In the reviewer search: ↑ ↓ move, Enter adds, Backspace in an empty box removes the last one, Esc closes the list.
    private void OnReviewerKeyDown(object? sender, KeyEventArgs e)
    {
        if (Picker is not { } picker)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Down or Key.Up:
                picker.Move(e.Key == Key.Down ? +1 : -1);
                if (picker.SelectedRow is { } row)
                {
                    ReviewerList.ScrollIntoView(row);
                }

                break;
            case Key.Enter when picker.Rows.Count > 0:
                picker.Add(null);
                break;
            case Key.Back when picker.Query.Length == 0:
                picker.RemoveLast();
                break;
            case Key.Escape when picker.IsSearching:
                picker.IsSearching = false;
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    // About 75% of the main window (never below the minimum size), centered on it.
    private void SizeToOwner()
    {
        if (Owner is not Window owner)
        {
            return;
        }

        Width = Math.Max(MinWidth, owner.Bounds.Width * OwnerShare);
        Height = Math.Max(MinHeight, owner.Bounds.Height * OwnerShare);
        var scale = owner.RenderScaling;
        Position = new Avalonia.PixelPoint(
            owner.Position.X + (int)((owner.Bounds.Width - Width) / 2 * scale),
            owner.Position.Y + (int)((owner.Bounds.Height - Height) / 2 * scale));
    }

    private void OnBaseSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not CreatePullRequestViewModel viewModel)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Down or Key.Up:
                viewModel.MoveBaseSelection(e.Key == Key.Down ? +1 : -1);
                if (viewModel.SelectedBaseRow is { } row)
                {
                    BaseList.ScrollIntoView(row);
                }

                break;
            case Key.Enter:
                viewModel.ChooseBase(null);
                BaseButton.Focus();
                break;
            case Key.Escape:
                viewModel.IsBaseFinderOpen = false;
                BaseButton.Focus();
                break;
            default:
                return;
        }

        e.Handled = true;
    }
}
