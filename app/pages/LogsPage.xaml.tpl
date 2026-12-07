<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Grid Margin="36,12,36,20">
    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
    <PageHeader Title="Логи" Sub="Живой журнал приложения и ядер"><Button Content="Очистить" Command="{Binding ClearLogCmd}" Margin="0,0,8,0" Padding="14,6"/><Button Content="Сохранить" Command="{Binding SaveLogCmd}" Margin="0,0,8,0" Padding="14,6"/><Button Content="Диагностика для поддержки" Command="{Binding SaveDiagnosticsCmd}" Padding="14,6"/><Button Content="{Binding UploadButtonText}" Command="{Binding SendDiagnosticsUploadCmd}" Visibility="{Vis UploadEnabled}" Margin="8,0,0,0" Padding="14,6" Style="{StaticResource AccentButtonStyle}" ToolTipService.ToolTip="{Binding UploadHint}"/></PageHeader>
    <Grid Grid.Row="1" Margin="0,-6,0,10" ColumnSpacing="10"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
      <TextBlock Text="{Binding InstallCodeLine}" Style="{StaticResource Mono}" VerticalAlignment="Center" IsTextSelectionEnabled="True"/>
      <Button Grid.Column="1" Command="{Binding CopyInstallCodeCmd}" Padding="8,3" ToolTipService.ToolTip="Скопировать код установки: по нему поддержка найдёт журналы этой программы"><Icon Glyph="E8C8" Size="12"/></Button>
      <TextBlock Grid.Column="2" Text="{Binding UploadNote}" Visibility="{Vis HasUploadNote}" Style="{StaticResource Muted}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
    </Grid>
    <Grid Grid.Row="2" Margin="0,0,0,12"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
      <TextBox Text="{Txt LogQuery}" Hint="Поиск по тексту и источнику" Padding="10,7"/>
      <ComboBox Grid.Column="1" ItemsSource="{Binding LevelNames}" SelectedIndex="{Binding LogLevel, Mode=TwoWay}" Margin="8,0,0,0" Width="170"/>
      <StackPanel Grid.Column="2" Orientation="Horizontal" Margin="12,0,0,0" VerticalAlignment="Center"><TextBlock Text="Пауза" VerticalAlignment="Center" Margin="0,0,10,0"/><Toggle Bind="LogPaused"/></StackPanel>
    </Grid>
    <Border Grid.Row="3" Style="{StaticResource Card}" Padding="2,6">
      <ListView x:Name="LogList" ItemsSource="{Binding LogVisible}" SelectionMode="None" IsItemClickEnabled="False">
        <ListView.ItemContainerStyle><Style TargetType="ListViewItem"><Setter Property="MinHeight" Value="0"/><Setter Property="Padding" Value="10,0"/><Setter Property="Margin" Value="0"/><Setter Property="UseSystemFocusVisuals" Value="False"/></Style></ListView.ItemContainerStyle>
        <ListView.ItemTemplate><DataTemplate>
          <Grid Height="20" ColumnSpacing="10"><Grid.ColumnDefinitions><ColumnDefinition Width="68"/><ColumnDefinition Width="44"/><ColumnDefinition Width="64"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
            <TextBlock Text="{Binding Time}" Style="{StaticResource Mono}" Opacity="0.55" VerticalAlignment="Center"/>
            <TextBlock Grid.Column="1" Text="{Binding Level}" Style="{StaticResource Mono}" FontWeight="SemiBold" Foreground="{Brush LevelBrush Level}" VerticalAlignment="Center"/>
            <TextBlock Grid.Column="2" Text="{Binding Source}" Style="{StaticResource Mono}" Opacity="0.65" TextTrimming="CharacterEllipsis" VerticalAlignment="Center"/>
            <TextBlock Grid.Column="3" Text="{Binding Shown}" Style="{StaticResource Mono}" TextWrapping="NoWrap" TextTrimming="CharacterEllipsis" VerticalAlignment="Center"/></Grid>
        </DataTemplate></ListView.ItemTemplate>
      </ListView>
    </Border>
  </Grid>
</UserControl>
