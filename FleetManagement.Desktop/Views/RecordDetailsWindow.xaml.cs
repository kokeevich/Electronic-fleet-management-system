using System.Windows;
using FleetManagement.Services;

namespace FleetManagement.Views;

public partial class RecordDetailsWindow : Window
{
    public RecordDetailsWindow(CatalogRow row)
    {
        InitializeComponent();
        DataContext = row;
    }
}
