using System.Windows;

namespace CityConnection.Client;

public partial class MainWindow
{
    private void AchievementsButton_Click(object sender, RoutedEventArgs e)
    {
        if (AchievementsListBox.Visibility == Visibility.Visible)
        {
            AchievementsListBox.Visibility = Visibility.Collapsed;
            return;
        }

        ScoresDataGrid.Visibility = Visibility.Collapsed;
        CloseScoresButton.Visibility = Visibility.Collapsed;
        AchievementsListBox.Visibility = Visibility.Visible;
    }
}
