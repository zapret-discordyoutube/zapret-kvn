<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Grid Margin="36,12,36,20">
    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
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
    <Border Grid.Row="3" Style="{StaticResource Card}" Padding="14,10" Margin="0,0,0,12" Visibility="{Vis HasProblems}">
      <StackPanel Spacing="6">
        <Grid ColumnSpacing="12"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
          <TextBlock Text="Ошибки и предупреждения" Style="{StaticResource Section}" Margin="0" VerticalAlignment="Center"/>
          <TextBlock Grid.Column="1" Text="{Binding ProblemsSummary}" Style="{StaticResource Muted}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
          <Button Grid.Column="2" Content="Скопировать" Command="{Binding CopyProblemsCmd}" Padding="12,4"/>
          <Button Grid.Column="3" Content="Убрать" Command="{Binding ClearProblemsCmd}" Padding="12,4" ToolTipService.ToolTip="Очистить этот список. Журнал ниже останется"/>
        </Grid>
        <ScrollViewer MaxHeight="190" VerticalScrollBarVisibility="Auto">
          <ItemsControl ItemsSource="{Binding ProblemRows}"><ItemsControl.ItemTemplate><DataTemplate>
            <Grid ColumnSpacing="12" Padding="0,3" Background="Transparent" ToolTipService.ToolTip="{Binding Hint}"><Grid.ColumnDefinitions><ColumnDefinition Width="76"/><ColumnDefinition Width="230"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="84"/></Grid.ColumnDefinitions>
              <TextBlock Text="{Binding Severity}" FontWeight="SemiBold" Foreground="{Brush LevelBrush SeverityKey}" VerticalAlignment="Center"/>
              <TextBlock Grid.Column="1" Text="{Binding Title}" TextTrimming="CharacterEllipsis" VerticalAlignment="Center"/>
              <TextBlock Grid.Column="2" Text="{Binding Shown}" Style="{StaticResource Muted}" TextWrapping="NoWrap" TextTrimming="CharacterEllipsis" VerticalAlignment="Center"/>
              <TextBlock Grid.Column="3" Text="{Binding Count}" FontWeight="SemiBold" VerticalAlignment="Center"/>
              <TextBlock Grid.Column="4" Text="{Binding When}" Style="{StaticResource Muted}" HorizontalAlignment="Right" VerticalAlignment="Center"/>
            </Grid>
          </DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
        </ScrollViewer>
      </StackPanel>
    </Border>
    <Border Grid.Row="4" Style="{StaticResource Card}" Padding="2,6">
      <ListView x:Name="LogList" ItemsSource="{Binding LogVisible}" SelectionMode="None" IsItemClickEnabled="False">
        <ListView.ItemContainerStyle><Style TargetType="ListViewItem"><Setter Property="MinHeight" Value="0"/><Setter Property="Padding" Value="10,0"/><Setter Property="Margin" Value="0"/><Setter Property="UseSystemFocusVisuals" Value="False"/></Style></ListView.ItemContainerStyle>
        <ListView.ItemTemplate><DataTemplate>
          <Grid Height="20" ColumnSpacing="10"><Grid.ColumnDefinitions><ColumnDefinition Width="68"/><ColumnDefinition Width="44"/><ColumnDefinition Width="64"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
            <TextBlock Text="{Binding Time}" Style="{StaticResource Mono}" Opacity="0.55" VerticalAlignment="Center"/>
            <TextBlock Grid.Column="1" Text="{Binding Level}" Style="{StaticResource Mono}" FontWeight="SemiBold" Foreground="{Brush LevelBrush Level}" VerticalAlignment="Center"/>
            <TextBlock Grid.Column="2" Text="{Binding Source}" Style="{StaticResource Mono}" Opacity="0.65" TextTrimming="CharacterEllipsis" VerticalAlignment="Center"/>
            <TextBlock Grid.Column="3" Text="{Binding Kind}" Style="{StaticResource Mono}" Foreground="{Brush LevelBrush Level}" VerticalAlignment="Center"/>
            <TextBlock Grid.Column="4" Margin="-10,0,0,0" Text="{Binding ShownAfterKind}" Style="{StaticResource Mono}" TextWrapping="NoWrap" TextTrimming="CharacterEllipsis" VerticalAlignment="Center"/></Grid>
        </DataTemplate></ListView.ItemTemplate>
      </ListView>
    </Border>
  </Grid>
</UserControl>
