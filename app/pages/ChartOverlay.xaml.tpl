<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:ctl="using:Kvn.Ui.Controls">
  <Grid Background="{{R:SolidBackgroundFillColorBaseBrush}}" Padding="36,28,36,28">
    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
    <Grid>
      <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
      <StackPanel><TextBlock Text="Трафик" Style="{StaticResource PageTitle}"/><TextBlock Text="Наведите курсор на график, чтобы увидеть точные значения. Esc закрывает." Style="{StaticResource Muted}" Margin="2,2,0,0"/></StackPanel>
      <StackPanel Grid.Column="1" Orientation="Horizontal" VerticalAlignment="Center">
        <ComboBox ItemsSource="{Binding ChartRangeNames}" SelectedIndex="{Binding ChartRange, Mode=TwoWay}" Width="150" Margin="0,0,12,0"/>
        <ToggleButton Style="{StaticResource SeriesToggle}" BorderBrush="#4CA0FF" Content="Загрузка" IsChecked="{Binding ShowDown, Mode=TwoWay}" Margin="0,0,8,0"/>
        <ToggleButton Style="{StaticResource SeriesToggle}" BorderBrush="#2EC27E" Content="Отдача" IsChecked="{Binding ShowUp, Mode=TwoWay}" Margin="0,0,16,0"/>
        <Button Command="{Binding CloseChartCmd}" Style="{StaticResource GhostButton}" ToolTipService.ToolTip="Закрыть (Esc)"><Icon Glyph="E711" Size="14"/></Button>
      </StackPanel>
    </Grid>
    <Border Grid.Row="1" Style="{StaticResource Card}" Padding="10,16,10,8" Margin="0,16,0,16"><ctl:TrafficChart x:Name="Chart" Full="True"/></Border>
    <Grid Grid.Row="2"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="12"/><ColumnDefinition Width="*"/><ColumnDefinition Width="12"/><ColumnDefinition Width="*"/><ColumnDefinition Width="12"/><ColumnDefinition Width="*"/><ColumnDefinition Width="12"/><ColumnDefinition Width="*"/><ColumnDefinition Width="12"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
      <Border Grid.Column="0" Style="{StaticResource Card}" Padding="16,14"><StackPanel><TextBlock Text="Пик загрузки" Style="{StaticResource Muted}"/><TextBlock Text="{Binding PeakDownText}" FontSize="22" FontWeight="SemiBold" Margin="0,4,0,0" Foreground="#4CA0FF"/><TextBlock Text="{Binding PeakDownSub}" Style="{StaticResource Muted}" Margin="0,2,0,0" TextWrapping="Wrap"/></StackPanel></Border>
      <Border Grid.Column="2" Style="{StaticResource Card}" Padding="16,14"><StackPanel><TextBlock Text="Пик отдачи" Style="{StaticResource Muted}"/><TextBlock Text="{Binding PeakUpText}" FontSize="22" FontWeight="SemiBold" Margin="0,4,0,0" Foreground="#2EC27E"/><TextBlock Text="{Binding PeakUpSub}" Style="{StaticResource Muted}" Margin="0,2,0,0" TextWrapping="Wrap"/></StackPanel></Border>
      <Border Grid.Column="4" Style="{StaticResource Card}" Padding="16,14"><StackPanel><TextBlock Text="Средняя загрузка" Style="{StaticResource Muted}"/><TextBlock Text="{Binding AvgDownText}" FontSize="22" FontWeight="SemiBold" Margin="0,4,0,0"/><TextBlock Text="{Binding AvgDownSub}" Style="{StaticResource Muted}" Margin="0,2,0,0" TextWrapping="Wrap"/></StackPanel></Border>
      <Border Grid.Column="6" Style="{StaticResource Card}" Padding="16,14"><StackPanel><TextBlock Text="Средняя отдача" Style="{StaticResource Muted}"/><TextBlock Text="{Binding AvgUpText}" FontSize="22" FontWeight="SemiBold" Margin="0,4,0,0"/><TextBlock Text="{Binding AvgUpSub}" Style="{StaticResource Muted}" Margin="0,2,0,0" TextWrapping="Wrap"/></StackPanel></Border>
      <Border Grid.Column="8" Style="{StaticResource Card}" Padding="16,14"><StackPanel><TextBlock Text="За сеанс" Style="{StaticResource Muted}"/><TextBlock Text="{Binding SessionDownText}" FontSize="22" FontWeight="SemiBold" Margin="0,4,0,0"/><TextBlock Text="{Binding SessionUpText}" Style="{StaticResource Muted}" Margin="0,2,0,0" TextWrapping="Wrap"/></StackPanel></Border>
      <Border Grid.Column="10" Style="{StaticResource Card}" Padding="16,14"><StackPanel><TextBlock Text="Запусков" Style="{StaticResource Muted}"/><TextBlock Text="{Binding LaunchesText}" FontSize="22" FontWeight="SemiBold" Margin="0,4,0,0"/><TextBlock Text="{Binding LaunchesSince}" Style="{StaticResource Muted}" Margin="0,2,0,0" TextWrapping="Wrap"/></StackPanel></Border>
    </Grid>
  </Grid>
</UserControl>
