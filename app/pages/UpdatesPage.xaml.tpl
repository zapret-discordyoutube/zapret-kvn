<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel Margin="36,12,36,28">
    <PageHeader Title="Обновления" Sub="Приложение и родные ядра"/>
    <Border Style="{StaticResource Card}" Padding="22">
      <Grid><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
        <Border Width="56" Height="56" CornerRadius="14" Margin="0,0,18,0"><Border.Background><LinearGradientBrush StartPoint="0,0" EndPoint="1,1"><GradientStop Color="#4CA0FF" Offset="0"/><GradientStop Color="#2EC5CE" Offset="1"/></LinearGradientBrush></Border.Background><Icon Glyph="E895" Size="26" Foreground="White" HorizontalAlignment="Center" VerticalAlignment="Center"/></Border>
        <StackPanel Grid.Column="1" VerticalAlignment="Center"><TextBlock Text="Zapret KVN" FontSize="18" FontWeight="SemiBold"/><TextBlock Text="{Binding UpdateText}" Style="{StaticResource Muted}" FontSize="13"/><ProgressBar Value="{Binding UpdatePercent, Mode=OneWay}" Maximum="100" Margin="0,8,24,0" Visibility="{Vis UpdateBusy}"/></StackPanel>
        <StackPanel Grid.Column="2" Orientation="Horizontal" VerticalAlignment="Center"><Button Content="Проверить" Command="{Binding CheckUpdatesCmd}" Margin="0,0,8,0" Padding="16,7"/><Button Content="Скачать и установить" Command="{Binding InstallUpdateCmd}" Visibility="{Vis UpdateAvailable}" Style="{StaticResource PrimaryButton}" Padding="16,7"/></StackPanel>
      </Grid>
    </Border>
    <TextBlock Text="Родные ядра" Style="{StaticResource Section}"/>
    <Border Style="{StaticResource Card}" Padding="8"><StackPanel>
      <StackPanel Orientation="Horizontal" Margin="8,4,8,8"><Button Content="Обновить выбранное ядро" Command="{Binding UpdateCoreCmd}" Padding="14,6"/></StackPanel>
      <ListView ItemsSource="{Binding Cores}" SelectedItem="{Binding SelectedCore, Mode=TwoWay}" SelectionMode="Single"><ListView.ItemTemplate><DataTemplate>
        <Grid Height="64" MinWidth="620"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="120"/><ColumnDefinition Width="200"/></Grid.ColumnDefinitions>
          <StackPanel VerticalAlignment="Center"><TextBlock Text="{Binding Name}" FontWeight="SemiBold" FontSize="15"/><TextBlock Text="{Binding Role}" Style="{StaticResource Muted}"/></StackPanel>
          <TextBlock Grid.Column="1" Text="{Binding Version}" Style="{StaticResource Mono}" VerticalAlignment="Center"/>
          <StackPanel Grid.Column="2" VerticalAlignment="Center" Margin="0,0,8,0"><TextBlock Text="{Binding Status}" HorizontalAlignment="Right"/><ProgressBar Value="{Binding Progress, Mode=OneWay}" Maximum="100" Margin="0,4,0,0" Visibility="{Vis Busy}"/></StackPanel>
        </Grid></DataTemplate></ListView.ItemTemplate></ListView></StackPanel></Border>
  </StackPanel></ScrollViewer>
</UserControl>
