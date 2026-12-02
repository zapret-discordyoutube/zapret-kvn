<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <StackPanel MaxWidth="720" HorizontalAlignment="Center" Spacing="6">
    <TextBlock Text="Адрес подписки" FontWeight="SemiBold"/>
    <TextBox Text="{Txt Url}" Hint="https://…"/>
    <TextBlock Text="{Binding UrlProblem}" Foreground="#E5484D" FontSize="12" TextWrapping="Wrap"/>
    <TextBlock Text="Ссылку даёт провайдер. Серверы подписки появятся в списке, а само приложение будет обновлять её по расписанию." Style="{StaticResource Muted}" FontSize="12" TextWrapping="Wrap"/>
    <TextBlock Text="Название" FontWeight="SemiBold" Margin="0,16,0,0"/>
    <TextBox Text="{Txt Name}" Hint="Как показывать подписку в списке"/>
    <TextBlock Text="Пусто — название берётся у провайдера" Style="{StaticResource Muted}" FontSize="12"/>
    <TextBlock Text="Дополнительно" FontWeight="SemiBold" Margin="0,18,0,0"/>
    <Border Style="{StaticResource RowCard}"><Grid><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
      <StackPanel><TextBlock Text="Передавать идентификатор устройства (HWID)"/><TextBlock Text="Включите, если провайдер пишет «требуется HWID» или ограничивает число устройств" Style="{StaticResource Muted}" FontSize="12" TextWrapping="Wrap"/></StackPanel>
      <Toggle Grid.Column="1" Bind="SendHwid"/></Grid></Border>
    <Border Style="{StaticResource RowCard}"><Grid><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
      <StackPanel><TextBlock Text="Как приложение представляется провайдеру"/><TextBlock Text="Некоторые подписки отдают серверы только определённому клиенту" Style="{StaticResource Muted}" FontSize="12" TextWrapping="Wrap"/></StackPanel>
      <ComboBox Grid.Column="1" Width="220" SelectedIndex="{Binding ProfileIndex, Mode=TwoWay}"><ComboBoxItem Content="Приложение (по умолчанию)"/><ComboBoxItem Content="Happ"/><ComboBoxItem Content="INCY"/><ComboBoxItem Content="v2rayTun"/></ComboBox></Grid></Border>
  </StackPanel>
</UserControl>
