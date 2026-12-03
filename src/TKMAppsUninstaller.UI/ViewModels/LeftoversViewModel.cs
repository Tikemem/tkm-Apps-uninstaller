using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using TKMAppsUninstaller.Core.Models;
using TKMAppsUninstaller.Core.Scanning;

namespace TKMAppsUninstaller.UI.ViewModels;

public class LeftoversViewModel : ObservableObject
{
    private string _statusMessage = string.Empty;
    private bool _isCleaning;

    public ObservableCollection<LeftoverItem> Items { get; } = new();

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public bool IsCleaning
    {
        get => _isCleaning;
        set => SetProperty(ref _isCleaning, value);
    }

    public int SelectedCount => Items.Count(i => i.IsSelected);

    public ICommand CleanSelectedCommand { get; }
    public ICommand SelectAllCommand { get; }
    public ICommand UnselectAllCommand { get; }

    public LeftoversViewModel()
    {
        CleanSelectedCommand = new AsyncRelayCommand(CleanSelectedAsync, () => !IsCleaning && SelectedCount > 0);
        SelectAllCommand = new RelayCommand(() => SetAllSelected(true));
        UnselectAllCommand = new RelayCommand(() => SetAllSelected(false));
    }

    private void SetAllSelected(bool selected)
    {
        foreach (var item in Items)
        {
            item.IsSelected = selected;
        }
        OnPropertyChanged(nameof(SelectedCount));
    }

    private async Task CleanSelectedAsync()
    {
        IsCleaning = true;
        StatusMessage = "Excluindo resíduos selecionados...";

        var toRemove = Items.Where(i => i.IsSelected).ToList();
        var deletedItems = new System.Collections.Generic.List<LeftoverItem>();
        var failedCount = 0;

        await Task.Run(() =>
        {
            foreach (var item in toRemove)
            {
                if (LeftoverScanner.DeleteLeftover(item, out _))
                {
                    deletedItems.Add(item);
                }
                else
                {
                    failedCount++;
                }
            }
        });

        // Remove da lista apenas os itens efetivamente excluídos
        foreach (var item in deletedItems)
        {
            Items.Remove(item);
        }

        IsCleaning = false;
        StatusMessage = failedCount == 0
            ? $"{deletedItems.Count} item(ns) residual(is) removido(s) com sucesso!"
            : $"{deletedItems.Count} removido(s); {failedCount} não puderam ser excluídos (em uso ou sem permissão).";
        OnPropertyChanged(nameof(SelectedCount));
    }
}
