<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <StackPanel MaxWidth="720" HorizontalAlignment="Center" Spacing="6">
    <TextBlock Text="Название" FontWeight="SemiBold"/>
    <TextBox Text="{Txt Name}" Hint="Как показывать подписку в списке"/>
    <TextBlock Text="Пусто — название берётся у провайдера" Style="{StaticResource Muted}" FontSize="12"/>

    <TextBlock Text="Адрес подписки" FontWeight="SemiBold" Margin="0,14,0,0"/>
    <TextBox Text="{Txt Url}" Hint="https://…"/>
    <TextBlock Text="{Binding UrlProblem}" Foreground="#E5484D" FontSize="12" TextWrapping="Wrap"/>

    <TextBlock Text="Обновление" FontWeight="SemiBold" Margin="0,18,0,0"/>
    <Border Style="{StaticResource RowCard}"><Grid><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
      <StackPanel><TextBlock Text="Обновлять автоматически"/><TextBlock Text="Подписка сама перечитывается по расписанию" Style="{StaticResource Muted}" FontSize="12"/></StackPanel>
      <Toggle Grid.Column="1" Bind="AutoUpdate"/></Grid></Border>
    <Border Style="{StaticResource RowCard}" IsHitTestVisible="True"><Grid><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
      <StackPanel Margin="0,0,16,0"><TextBlock Text="Как часто"/><TextBlock Text="«По данным провайдера» — столько, сколько он просит (если не просит — раз в сутки)" Style="{StaticResource Muted}" FontSize="12" TextWrapping="Wrap"/></StackPanel>
      <ComboBox Grid.Column="1" Width="220" SelectedIndex="{Binding IntervalIndex, Mode=TwoWay}" IsEnabled="{Binding IntervalEnabled}"><ComboBoxItem Content="По данным провайдера"/><ComboBoxItem Content="Каждый час"/><ComboBoxItem Content="Каждые 3 часа"/><ComboBoxItem Content="Каждые 6 часов"/><ComboBoxItem Content="Каждые 12 часов"/><ComboBoxItem Content="Раз в сутки"/><ComboBoxItem Content="Раз в 3 суток"/></ComboBox></Grid></Border>

    <TextBlock Text="Как приложение представляется провайдеру" FontWeight="SemiBold" Margin="0,18,0,0"/>
    <ComboBox SelectedIndex="{Binding ProfileIndex, Mode=TwoWay}" HorizontalAlignment="Stretch"><ComboBoxItem Content="Приложение (по умолчанию)"/><ComboBoxItem Content="Happ"/><ComboBoxItem Content="INCY"/><ComboBoxItem Content="v2rayTun"/><ComboBoxItem Content="Свой User-Agent"/></ComboBox>
    <TextBlock Text="{Binding ProfileHint}" Style="{StaticResource Muted}" FontSize="12" TextWrapping="Wrap"/>
    <TextBlock Text="User-Agent" Margin="0,8,0,0"/>
    <TextBox Text="{Txt UserAgent}" Hint="Например: Happ/2.7.0"/>
    <TextBlock Text="{Binding UserAgentHint}" Style="{StaticResource Muted}" FontSize="12" TextWrapping="Wrap"/>

    <TextBlock Text="Идентификатор устройства (HWID)" FontWeight="SemiBold" Margin="0,18,0,0"/>
    <Border Style="{StaticResource RowCard}"><Grid><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
      <StackPanel><TextBlock Text="Передавать HWID провайдеру"/><TextBlock Text="{Binding HwidHint}" Style="{StaticResource Muted}" FontSize="12" TextWrapping="Wrap"/></StackPanel>
      <Toggle Grid.Column="1" Bind="SendHwid"/></Grid></Border>
    <TextBox Text="{Txt Hwid}" Hint="Свой HWID (необязательно)" IsEnabled="{Binding HwidEnabled}"/>
    <TextBlock Text="{Binding HwidWarning}" Foreground="#F5A623" FontSize="12" TextWrapping="Wrap" Visibility="{Vis HasHwidWarning}"/>
  </StackPanel>
</UserControl>
