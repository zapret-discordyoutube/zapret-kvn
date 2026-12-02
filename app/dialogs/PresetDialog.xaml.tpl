<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:ctl="using:Kvn.Ui.Controls">
  <Grid Tag="wide" RowSpacing="6">
    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
    <TextBlock Text="Название" Style="{StaticResource Muted}"/>
    <TextBox Grid.Row="1" Text="{Txt Name}" IsEnabled="{Binding NameEditable}"/>
    <TextBlock Grid.Row="2" Text="Описание" Style="{StaticResource Muted}" Margin="0,6,0,0"/>
    <TextBox Grid.Row="3" Text="{Txt Description}"/>
    <TextBlock Grid.Row="4" Text="Аргументы winws2, по одному в строке (строка с # — комментарий). Ctrl+Пробел — подсказки, Ctrl+F — поиск, Ctrl+/ — комментарий" Style="{StaticResource Muted}" Margin="0,6,0,0" TextWrapping="Wrap"/>
    <ctl:CodeView Grid.Row="5" LanguageName="winws2" Text="{Binding Text, Mode=TwoWay}"/>
  </Grid>
</UserControl>
