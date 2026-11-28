<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Grid Margin="36,12,36,20">
    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
    <Grid Grid.Row="0" Margin="0,0,0,10">
      <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
      <TextBox Text="{Txt Search}" Hint="Поиск по серверам" MinWidth="180" ToolTipService.ToolTip="Ищет по имени, провайдеру, протоколу и адресу"/>
      <ComboBox Grid.Column="1" ItemsSource="{Binding ProtoNames}" SelectedIndex="{Binding ProtoFilter, Mode=TwoWay}" Margin="8,0,0,0" Width="160"/>
      <ComboBox Grid.Column="2" ItemsSource="{Binding GroupNames}" SelectedIndex="{Binding Cfg.GroupMode, Mode=TwoWay}" Margin="8,0,0,0" Width="150"/>
      <ToggleButton Grid.Column="3" Style="{StaticResource ChipToggle}" Content="★" IsChecked="{Binding FavOnly, Mode=TwoWay}" Margin="8,0,0,0" ToolTipService.ToolTip="Только избранные"/>
      <Button Grid.Column="4" Command="{Binding PingAllCmd}" Content="{Binding PingAllText}" Margin="8,0,0,0" Padding="14,0"/>
      <Button Grid.Column="5" Command="{Binding SpeedAllCmd}" Content="{Binding SpeedAllText}" Margin="8,0,0,0" Padding="14,0"/>
      <Button Grid.Column="6" Style="{StaticResource PrimaryButton}" Command="{Binding AddServerCmd}" Margin="8,0,0,0" Padding="14,0"><StackPanel Orientation="Horizontal"><Icon Glyph="E710" Size="13" Margin="0,0,8,0" VerticalAlignment="Center"/><TextBlock Text="Добавить"/></StackPanel></Button>
      <Button x:Name="MoreBtn" Grid.Column="7" Style="{StaticResource GhostButton}" Margin="8,0,0,0"><Icon Glyph="E712" Size="16"/></Button>
    </Grid>
    <Border Grid.Row="1" Style="{StaticResource Card}" Padding="0">
      <Grid>
        <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
        <Grid Grid.Row="1" Margin="16,12,16,8">
          <Grid.ColumnDefinitions><ColumnDefinition Width="26"/><ColumnDefinition Width="56"/><ColumnDefinition Width="*" MinWidth="170"/><ColumnDefinition Width="130"/><ColumnDefinition Width="128"/><ColumnDefinition Width="78"/><ColumnDefinition Width="140"/><ColumnDefinition Width="92"/><ColumnDefinition Width="104"/></Grid.ColumnDefinitions>
          <TextBlock Grid.Column="0" Text="" Style="{StaticResource Muted}"/>
          <Button Grid.Column="1" Style="{StaticResource TextBlockButtonStyle}" Command="{Binding SortCmd}" CommandParameter="country" Padding="0"><StackPanel Orientation="Horizontal"><TextBlock Text="Страна" Style="{StaticResource Muted}"/><TextBlock Text="{Binding MarkCountry}" Style="{StaticResource Muted}" Margin="4,0,0,0"/></StackPanel></Button>
          <Button Grid.Column="2" Style="{StaticResource TextBlockButtonStyle}" Command="{Binding SortCmd}" CommandParameter="name" Padding="0"><StackPanel Orientation="Horizontal"><TextBlock Text="Название" Style="{StaticResource Muted}"/><TextBlock Text="{Binding MarkName}" Style="{StaticResource Muted}" Margin="4,0,0,0"/></StackPanel></Button>
          <Button Grid.Column="3" Style="{StaticResource TextBlockButtonStyle}" Command="{Binding SortCmd}" CommandParameter="group" Padding="0"><StackPanel Orientation="Horizontal"><TextBlock Text="Провайдер" Style="{StaticResource Muted}"/><TextBlock Text="{Binding MarkGroup}" Style="{StaticResource Muted}" Margin="4,0,0,0"/></StackPanel></Button>
          <Button Grid.Column="4" Style="{StaticResource TextBlockButtonStyle}" Command="{Binding SortCmd}" CommandParameter="proto" Padding="0"><StackPanel Orientation="Horizontal"><TextBlock Text="Протокол" Style="{StaticResource Muted}"/><TextBlock Text="{Binding MarkProto}" Style="{StaticResource Muted}" Margin="4,0,0,0"/></StackPanel></Button>
          <Button Grid.Column="5" Style="{StaticResource TextBlockButtonStyle}" Command="{Binding SortCmd}" CommandParameter="core" Padding="0"><StackPanel Orientation="Horizontal"><TextBlock Text="Ядро" Style="{StaticResource Muted}"/><TextBlock Text="{Binding MarkCore}" Style="{StaticResource Muted}" Margin="4,0,0,0"/></StackPanel></Button>
          <TextBlock Grid.Column="6" Text="Адрес" Style="{StaticResource Muted}" VerticalAlignment="Center"/>
          <Button Grid.Column="7" Style="{StaticResource TextBlockButtonStyle}" Command="{Binding SortCmd}" CommandParameter="ping" Padding="0" HorizontalAlignment="Right"><StackPanel Orientation="Horizontal"><TextBlock Text="Пинг" Style="{StaticResource Muted}"/><TextBlock Text="{Binding MarkPing}" Style="{StaticResource Muted}" Margin="4,0,0,0"/></StackPanel></Button>
          <TextBlock Grid.Column="8" Text="Скорость" Style="{StaticResource Muted}" HorizontalAlignment="Right" VerticalAlignment="Center"/>
        </Grid>
        <ListView x:Name="Table" Grid.Row="2" ItemsSource="{Binding Rows}" SelectedItem="{Binding SelectedRow, Mode=TwoWay}" SelectionMode="Single">
          <ListView.ItemContainerStyle><Style TargetType="ListViewItem"><Setter Property="MinHeight" Value="42"/><Setter Property="Padding" Value="16,0,16,0"/><Setter Property="HorizontalContentAlignment" Value="Stretch"/></Style></ListView.ItemContainerStyle>
          <ListView.ItemTemplate><DataTemplate>
            <Grid Height="42">
              <Grid Visibility="{Vis IsHeader}">
                <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                <Button Command="{Binding ToggleCmd}" Background="Transparent" BorderThickness="0" Padding="2,4"><TextBlock FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" Text="{Binding Chevron}" FontSize="12"/></Button>
                <TextBlock Grid.Column="1" Text="{Binding Title}" FontWeight="SemiBold" VerticalAlignment="Center" Margin="8,0,0,0"/>
                <Border Grid.Column="2" Style="{StaticResource Pill}" VerticalAlignment="Center"><TextBlock Text="{Binding Count}" Style="{StaticResource Muted}"/></Border>
              </Grid>
              <Grid Visibility="{Vis NotHeader}">
                <Grid.ColumnDefinitions><ColumnDefinition Width="26"/><ColumnDefinition Width="56"/><ColumnDefinition Width="*" MinWidth="170"/><ColumnDefinition Width="130"/><ColumnDefinition Width="128"/><ColumnDefinition Width="78"/><ColumnDefinition Width="140"/><ColumnDefinition Width="92"/><ColumnDefinition Width="104"/></Grid.ColumnDefinitions>
                <TextBlock FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" Text="{Binding Server.Star}" Foreground="#F5A623" VerticalAlignment="Center" FontSize="12"/>
                <Grid Grid.Column="1" VerticalAlignment="Center" HorizontalAlignment="Left" ToolTipService.ToolTip="{Binding Server.Country}"><Border Width="28" Height="20" CornerRadius="3" Background="#22808080"><TextBlock Text="{Binding Server.Country}" Style="{StaticResource Muted}" FontSize="10" HorizontalAlignment="Center" VerticalAlignment="Center"/></Border><Border Width="28" Height="20" CornerRadius="3" BorderThickness="1" BorderBrush="#33808080"><Image Source="{Brush FlagImage Server.Country}" Stretch="UniformToFill"/></Border></Grid>
                <StackPanel Grid.Column="2" Orientation="Horizontal" VerticalAlignment="Center"><TextBlock Text="{Binding Server.CurrentMark}" Foreground="#2EC27E" Margin="0,0,6,0"/><TextBlock Text="{Binding Server.Name}" TextTrimming="CharacterEllipsis"/></StackPanel>
                <TextBlock Grid.Column="3" Text="{Binding Server.Group}" Style="{StaticResource Muted}" FontSize="13" VerticalAlignment="Center"/>
                <Border Grid.Column="4" Style="{StaticResource Pill}" VerticalAlignment="Center" HorizontalAlignment="Left"><TextBlock Text="{Binding Server.Proto}" Style="{StaticResource Muted}"/></Border>
                <TextBlock Grid.Column="5" Text="{Binding Server.Core}" Style="{StaticResource Muted}" FontSize="13" VerticalAlignment="Center"/>
                <TextBlock Grid.Column="6" Text="{Binding Server.Address}" Style="{StaticResource Mono}" Opacity="0.75" VerticalAlignment="Center"/>
                <StackPanel Grid.Column="7" Orientation="Horizontal" HorizontalAlignment="Right" VerticalAlignment="Center"><Ellipse Width="8" Height="8" Fill="{Brush PingBrush Server.PingKind}" Margin="0,0,8,0"/><TextBlock Text="{Binding Server.PingText}" FontWeight="SemiBold" Foreground="{Brush PingBrush Server.PingKind}"/></StackPanel>
                <TextBlock Grid.Column="8" Text="{Binding Server.SpeedText}" FontWeight="SemiBold" Foreground="{Brush PingBrush Server.SpeedKind}" HorizontalAlignment="Right" VerticalAlignment="Center"/>
              </Grid>
            </Grid>
          </DataTemplate></ListView.ItemTemplate>
        </ListView>
      </Grid>
    </Border>
    <Border Grid.Row="2" Style="{StaticResource Card}" Padding="18,10" Margin="0,10,0,0">
      <Grid>
        <StackPanel Visibility="{Vis NoSelected}" Orientation="Horizontal"><TextBlock Text="{Binding CountText}" FontWeight="SemiBold" VerticalAlignment="Center"/><TextBlock Text="   ·   Выберите сервер; двойной щелчок подключает" Style="{StaticResource Muted}" FontSize="13" VerticalAlignment="Center"/></StackPanel>
        <Grid Visibility="{Vis HasSelected}">
          <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
          <StackPanel VerticalAlignment="Center">
            <StackPanel Orientation="Horizontal"><TextBlock Text="{Binding Selected.Name}" FontSize="16" FontWeight="SemiBold"/><Border Style="{StaticResource Pill}" Margin="10,0,0,0"><TextBlock Text="{Binding Selected.Proto}" Style="{StaticResource Muted}"/></Border><Border Style="{StaticResource Pill}" Margin="6,0,0,0"><TextBlock Text="{Binding Selected.Core}" Style="{StaticResource Muted}"/></Border></StackPanel>
            <TextBlock Style="{StaticResource Mono}" Opacity="0.65" Margin="0,4,0,0"><Run Text="{Binding Selected.Address}"/><Run Text=" · SNI "/><Run Text="{Binding Selected.Sni}"/><Run Text=" · "/><Run Text="{Binding Selected.Transport}"/></TextBlock>
            <TextBlock Text="{Binding Selected.ServicesText}" Style="{StaticResource Muted}" Margin="0,4,0,0" TextWrapping="Wrap" Visibility="{Vis Selected.HasServices}" ToolTipService.ToolTip="Что открывается через этот сервер: результат последнего теста скорости"/>
          </StackPanel>
          <StackPanel Grid.Column="1" Orientation="Horizontal" VerticalAlignment="Center">
            <Button Content="Подключиться" Command="{Binding ConnectSelectedCmd}" Style="{StaticResource ConnectButton}" Background="{StaticResource BrandGradient}" FontSize="14" Padding="22,8" Margin="0,0,8,0"/>
            <Button Content="Пинг" Command="{Binding PingSelectedCmd}" Padding="16,8" Margin="0,0,8,0"/>
            <Button x:Name="RowMore" Style="{StaticResource GhostButton}"><Icon Glyph="E712" Size="16"/></Button>
          </StackPanel>
        </Grid>
      </Grid>
    </Border>
  </Grid>
</UserControl>
