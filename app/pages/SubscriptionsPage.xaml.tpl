<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Grid Margin="36,12,36,20">
    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
    <Grid Margin="0,0,0,10"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><TextBlock Text="Источники серверов, обновление и срок действия" Style="{StaticResource Muted}" VerticalAlignment="Center"/><StackPanel Grid.Column="1" Orientation="Horizontal" VerticalAlignment="Center">
      <Button Content="Обновить все" Command="{Binding UpdateAllCmd}" IsEnabled="{Binding SubIdle}" Margin="0,0,8,0" Padding="14,6"/>
      <Button Style="{StaticResource PrimaryButton}" Command="{Binding AddSubCmd}" Padding="16,6" Margin="0,0,8,0"><StackPanel Orientation="Horizontal"><FontIcon Glyph="&#xE710;" FontSize="13" Margin="0,0,8,0" VerticalAlignment="Center"/><TextBlock Text="Добавить"/></StackPanel></Button>
      <Button x:Name="MoreBtn" Style="{StaticResource GhostButton}" AutomationProperties.Name="Ещё" ToolTipService.ToolTip="Ещё"><FontIcon Glyph="&#xE712;" FontSize="16" /></Button>
    </StackPanel></Grid>
    <ListView x:Name="List" Grid.Row="1" ItemsSource="{Binding Subs}" SelectedItem="{Binding SelectedSub, Mode=TwoWay}" SelectionMode="Single">
      <ListView.ItemContainerStyle><Style TargetType="ListViewItem"><Setter Property="MinHeight" Value="0"/><Setter Property="Padding" Value="0"/><Setter Property="Margin" Value="0,0,0,8"/><Setter Property="CornerRadius" Value="12"/><Setter Property="HorizontalContentAlignment" Value="Stretch"/><Setter Property="Background" Value="{ThemeResource KvnCardFill}"/><Setter Property="BorderBrush" Value="{ThemeResource KvnCardStroke}"/><Setter Property="BorderThickness" Value="1"/></Style></ListView.ItemContainerStyle>
      <ListView.ItemTemplate><DataTemplate>
        <Grid Padding="18,14" MinWidth="720"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="120"/><ColumnDefinition Width="200"/><ColumnDefinition Width="160"/></Grid.ColumnDefinitions>
          <Border Width="52" Height="52" CornerRadius="14" Background="#22808080" VerticalAlignment="Center" Margin="0,0,16,0">
            <Grid><FontIcon Glyph="&#xE774;" FontSize="24" Foreground="{ThemeResource AccentTextFillColorPrimaryBrush}" HorizontalAlignment="Center" VerticalAlignment="Center" Visibility="{Binding NotBusy, Converter={StaticResource Vis}}"/>
              <ProgressRing IsActive="{Binding IsBusy}" Width="26" Height="26" HorizontalAlignment="Center" VerticalAlignment="Center" Visibility="{Binding IsBusy, Converter={StaticResource Vis}}"/></Grid></Border>
          <StackPanel Grid.Column="1" VerticalAlignment="Center">
            <StackPanel Orientation="Horizontal"><TextBlock Text="{Binding Name}" FontSize="17" FontWeight="SemiBold" VerticalAlignment="Center"/>
              <Border Style="{StaticResource Pill}" Margin="10,0,0,0" Visibility="{Binding Auto, Converter={StaticResource Vis}}"><StackPanel Orientation="Horizontal"><FontIcon Glyph="&#xE72C;" FontSize="10" Margin="0,1,5,0" VerticalAlignment="Center"/><TextBlock Text="авто" Style="{StaticResource Muted}"/></StackPanel></Border></StackPanel>
            <TextBlock Text="{Binding Url}" Style="{StaticResource Mono}" Opacity="0.6" Margin="0,3,0,0"/>
            <StackPanel Orientation="Horizontal" Margin="0,7,0,0"><Border Style="{StaticResource Pill}" Padding="8,3"><StackPanel Orientation="Horizontal"><FontIcon Glyph="{Binding StatusGlyph}" FontSize="11" Margin="0,1,6,0" Foreground="{Binding StatusTone, Converter={StaticResource ToastBrush}}" VerticalAlignment="Center"/><TextBlock Text="{Binding Status}" Style="{StaticResource Muted}"/></StackPanel></Border>
              <TextBlock Text="{Binding Updated}" Style="{StaticResource Muted}" Margin="10,0,0,0" VerticalAlignment="Center"/></StackPanel>
            <StackPanel Orientation="Horizontal" Margin="0,8,0,0" Visibility="{Binding HasLinks, Converter={StaticResource Vis}}">
              <Button Command="{Binding OpenSupportCmd}" Visibility="{Binding HasSupport, Converter={StaticResource Vis}}" Margin="0,0,8,0" Padding="10,3" ToolTipService.ToolTip="{Binding SupportUrl}"><StackPanel Orientation="Horizontal"><FontIcon Glyph="&#xE8BD;" FontSize="12" Margin="0,1,6,0" VerticalAlignment="Center"/><TextBlock Text="Поддержка" FontSize="12"/></StackPanel></Button>
              <Button Command="{Binding OpenWebPageCmd}" Visibility="{Binding HasWebPage, Converter={StaticResource Vis}}" Padding="10,3" ToolTipService.ToolTip="{Binding WebPageUrl}"><StackPanel Orientation="Horizontal"><FontIcon Glyph="&#xE77B;" FontSize="12" Margin="0,1,6,0" VerticalAlignment="Center"/><TextBlock Text="Личный кабинет" FontSize="12"/></StackPanel></Button></StackPanel>
            <TextBlock Text="{Binding MovedNote}" FontSize="12" Foreground="{ThemeResource AccentTextFillColorPrimaryBrush}" Margin="0,6,0,0" TextWrapping="Wrap" Visibility="{Binding HasMovedNote, Converter={StaticResource Vis}}"/>
            <Border Visibility="{Binding HasAnnounce, Converter={StaticResource Vis}}" Margin="0,8,16,0" Padding="10,6" CornerRadius="8" Background="{ThemeResource SubtleFillColorSecondaryBrush}" HorizontalAlignment="Left">
              <StackPanel Orientation="Horizontal" Spacing="8"><FontIcon Glyph="&#xE946;" FontSize="13" VerticalAlignment="Center"/><TextBlock Text="{Binding Announce}" FontSize="12" TextWrapping="Wrap" MaxWidth="560"/></StackPanel>
            </Border></StackPanel>
          <StackPanel Grid.Column="2" VerticalAlignment="Center"><StackPanel Orientation="Horizontal"><FontIcon Glyph="&#xE968;" FontSize="15" Opacity="0.55" Margin="0,3,8,0" VerticalAlignment="Center"/><TextBlock Text="{Binding Nodes}" FontSize="22" FontWeight="SemiBold"/></StackPanel><TextBlock Text="серверов" Style="{StaticResource Muted}" Margin="23,0,0,0"/></StackPanel>
          <StackPanel Grid.Column="3" VerticalAlignment="Center" Margin="0,0,16,0"><StackPanel Orientation="Horizontal"><FontIcon Glyph="&#xE9D9;" FontSize="14" Opacity="0.55" Margin="0,2,8,0" VerticalAlignment="Center"/><TextBlock Text="{Binding Traffic}" Visibility="{Binding HasTraffic, Converter={StaticResource Vis}}"/><TextBlock Text="лимит трафика не указан" Style="{StaticResource Muted}" VerticalAlignment="Center" Visibility="{Binding HasTraffic, Converter={StaticResource Vis}, ConverterParameter=not}"/></StackPanel>
            <ProgressBar Minimum="0" Maximum="100" Value="{Binding TrafficPercent}" Height="4" Margin="0,7,0,0" Visibility="{Binding HasTraffic, Converter={StaticResource Vis}}"/></StackPanel>
          <StackPanel Grid.Column="4" VerticalAlignment="Center"><StackPanel Orientation="Horizontal"><FontIcon Glyph="&#xE787;" FontSize="14" Opacity="0.55" Margin="0,2,8,0" VerticalAlignment="Center"/><TextBlock Text="{Binding Expires}"/></StackPanel>
            <TextBlock Text="{Binding ExpiresNote}" FontSize="12" Foreground="{Binding ExpiresTone, Converter={StaticResource ToastBrush}}" Margin="22,3,0,0" Visibility="{Binding HasExpiresNote, Converter={StaticResource Vis}}"/></StackPanel>
        </Grid></DataTemplate></ListView.ItemTemplate>
    </ListView>
  </Grid>
</UserControl>
