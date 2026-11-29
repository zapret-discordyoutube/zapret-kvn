<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:ctl="using:Kvn.Ui.Controls">
  <Grid Margin="20,8,20,12">
    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
    <StackPanel Grid.Row="0" Margin="0,0,0,10" Spacing="8">
    <Grid>
      <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
      <TextBox Text="{Txt Search}" Hint="Поиск по серверам" MinWidth="180" ToolTipService.ToolTip="Ищет по имени, провайдеру, протоколу и адресу"/>
      <ComboBox Grid.Column="1" ItemsSource="{Binding ProtoNames}" SelectedIndex="{Binding ProtoFilter, Mode=TwoWay}" Margin="8,0,0,0" Width="160"/>
      <StackPanel Grid.Column="2" Orientation="Horizontal" Margin="8,0,0,0" Spacing="4">
        <Button x:Name="ViewBtn" Padding="12,0" ToolTipService.ToolTip="Группировка, сортировка и фильтры"><StackPanel Orientation="Horizontal" Spacing="8"><Icon Glyph="E71D" Size="14"/><TextBlock Text="Вид"/></StackPanel></Button>
        <ToggleButton x:Name="FoldersBtn" Style="{StaticResource ChipToggle}" IsChecked="{Binding Cfg.FoldersOn, Mode=TwoWay}" AutomationProperties.Name="Папки" AutomationProperties.HelpText="Открывать группы серверов по одной, как папки" ToolTipService.ToolTip="Папки: открывать группы по одной"><Icon Glyph="E8B7" Size="14"/></ToggleButton>
      </StackPanel>
      <ToggleButton Grid.Column="3" Style="{StaticResource ChipToggle}" Content="★" IsChecked="{Binding FavOnly, Mode=TwoWay}" Margin="8,0,0,0" ToolTipService.ToolTip="Только избранные"/>
      <Button Grid.Column="4" Command="{Binding PingAllCmd}" Content="{Binding PingAllText}" Margin="8,0,0,0" Padding="14,0"/>
      <Button Grid.Column="5" Command="{Binding SpeedAllCmd}" Content="{Binding SpeedAllText}" Margin="8,0,0,0" Padding="14,0"/>
      <Button Grid.Column="6" Style="{StaticResource PrimaryButton}" Command="{Binding AddServerCmd}" Margin="8,0,0,0" Padding="14,0"><StackPanel Orientation="Horizontal"><Icon Glyph="E710" Size="13" Margin="0,0,8,0" VerticalAlignment="Center"/><TextBlock Text="Добавить"/></StackPanel></Button>
      <Button x:Name="MoreBtn" Grid.Column="7" Style="{StaticResource GhostButton}" Margin="8,0,0,0"><Icon Glyph="E712" Size="16"/></Button>
    </Grid>
      <ItemsControl ItemsSource="{Binding Chips}" Visibility="{Vis HasChips}">
        <ItemsControl.ItemsPanel><ItemsPanelTemplate><StackPanel Orientation="Horizontal" Spacing="6"/></ItemsPanelTemplate></ItemsControl.ItemsPanel>
        <ItemsControl.ItemTemplate><DataTemplate>
          <Border CornerRadius="14" Background="#2A808080" Padding="12,3,4,3"><StackPanel Orientation="Horizontal" Spacing="4"><TextBlock Text="{Binding Text}" VerticalAlignment="Center" FontSize="12"/><Button Command="{Binding Clear}" Style="{StaticResource GhostButton}" Padding="0" MinWidth="22" MinHeight="22" Width="22" Height="22" ToolTipService.ToolTip="Убрать фильтр"><Icon Glyph="E711" Size="10"/></Button></StackPanel></Border>
        </DataTemplate></ItemsControl.ItemTemplate>
      </ItemsControl>
    </StackPanel>
    <Border Grid.Row="1" Background="Transparent" BorderThickness="0" Padding="0">
      <ScrollViewer HorizontalScrollBarVisibility="Auto" VerticalScrollBarVisibility="Disabled" HorizontalScrollMode="Auto" VerticalScrollMode="Disabled" ZoomMode="Disabled">
      <Grid x:Name="TableBox">
        <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
        <StackPanel Grid.Row="0" Visibility="{Vis Cfg.IsPages}" Margin="16,12,16,0" Spacing="10">
          <ItemsControl ItemsSource="{Binding Crumbs}">
            <ItemsControl.ItemsPanel><ItemsPanelTemplate><StackPanel Orientation="Horizontal"/></ItemsPanelTemplate></ItemsControl.ItemsPanel>
            <ItemsControl.ItemTemplate><DataTemplate>
              <StackPanel Orientation="Horizontal" Spacing="2">
                <Button Command="{Binding DataContext.GoCrumbCmd, ElementName=Table}" CommandParameter="{Binding}" Style="{StaticResource TextBlockButtonStyle}" Padding="6,2"><TextBlock Text="{Binding Title}" FontWeight="SemiBold"/></Button>
                <FontIcon Glyph="&#xE76C;" FontSize="10" Opacity="0.5" VerticalAlignment="Center" Visibility="{Vis NotLast}"/>
              </StackPanel>
            </DataTemplate></ItemsControl.ItemTemplate>
          </ItemsControl>
          <GridView ItemsSource="{Binding Cards}" Visibility="{Vis HasCards}" SelectionMode="None" IsItemClickEnabled="False" MaxHeight="360">
            <GridView.ItemTemplate><DataTemplate>
              <Button Command="{Binding DataContext.OpenGroupCmd, ElementName=Table}" CommandParameter="{Binding}" Width="236" Height="92" Padding="14,10" HorizontalContentAlignment="Stretch" VerticalContentAlignment="Stretch" CornerRadius="10">
                <Grid ColumnSpacing="12">
                  <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                  <Border Width="40" Height="28" CornerRadius="4" BorderThickness="1" BorderBrush="#33808080" Visibility="{Vis HasFlag}" VerticalAlignment="Top"><Image Source="{Brush FlagImage FlagCode}" Stretch="UniformToFill"/></Border>
                  <Border Width="40" Height="40" CornerRadius="10" Background="#22808080" Visibility="{Vis NoFlag}" VerticalAlignment="Top"><Icon Glyph="E8B7" Size="18"/></Border>
                  <StackPanel Grid.Column="1" VerticalAlignment="Center" Spacing="2"><TextBlock Text="{Binding Title}" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/><TextBlock Text="{Binding Summary}" Style="{StaticResource Muted}" FontSize="11" TextTrimming="CharacterEllipsis"/></StackPanel>
                  <StackPanel Grid.Column="2" VerticalAlignment="Top" HorizontalAlignment="Right" Spacing="4"><Border Style="{StaticResource Pill}"><TextBlock Text="{Binding CountText}" Style="{StaticResource Muted}"/></Border><Ellipse Width="8" Height="8" Fill="#2EC27E" HorizontalAlignment="Right" Visibility="{Vis HasConnected}"/></StackPanel>
                </Grid>
              </Button>
            </DataTemplate></GridView.ItemTemplate>
          </GridView>
        </StackPanel>
        <Grid x:Name="HeaderGrid" Grid.Row="1" Margin="10,8,10,6" Background="Transparent" ToolTipService.ToolTip="Правый щелчок — выбрать столбцы. Граница столбца — потянуть, чтобы изменить ширину">
          <Grid.ColumnDefinitions><ColumnDefinition Width="30"/><ColumnDefinition Width="62"/><ColumnDefinition Width="*" MinWidth="200"/><ColumnDefinition Width="128"/><ColumnDefinition Width="78"/><ColumnDefinition Width="170"/><ColumnDefinition Width="92"/><ColumnDefinition Width="104"/><ColumnDefinition Width="0"/><ColumnDefinition Width="0"/><ColumnDefinition Width="0"/><ColumnDefinition Width="0"/><ColumnDefinition Width="0"/><ColumnDefinition Width="0"/></Grid.ColumnDefinitions>
          <TextBlock Grid.Column="0" Text="" Style="{StaticResource Muted}"/>
          <Button Grid.Column="1" Style="{StaticResource TextBlockButtonStyle}" Command="{Binding SortCmd}" CommandParameter="country" Padding="0"><StackPanel Orientation="Horizontal"><TextBlock Text="Страна" Style="{StaticResource Muted}"/><TextBlock Text="{Binding MarkCountry}" Style="{StaticResource Muted}" Margin="4,0,0,0"/></StackPanel></Button>
          <Button Grid.Column="2" Style="{StaticResource TextBlockButtonStyle}" Command="{Binding SortCmd}" CommandParameter="name" Padding="0"><StackPanel Orientation="Horizontal"><TextBlock Text="Название" Style="{StaticResource Muted}"/><TextBlock Text="{Binding MarkName}" Style="{StaticResource Muted}" Margin="4,0,0,0"/></StackPanel></Button>
          <Button Grid.Column="3" Style="{StaticResource TextBlockButtonStyle}" Command="{Binding SortCmd}" CommandParameter="proto" Padding="0"><StackPanel Orientation="Horizontal"><TextBlock Text="Протокол" Style="{StaticResource Muted}"/><TextBlock Text="{Binding MarkProto}" Style="{StaticResource Muted}" Margin="4,0,0,0"/></StackPanel></Button>
          <Button Grid.Column="4" Style="{StaticResource TextBlockButtonStyle}" Command="{Binding SortCmd}" CommandParameter="core" Padding="0"><StackPanel Orientation="Horizontal"><TextBlock Text="Ядро" Style="{StaticResource Muted}"/><TextBlock Text="{Binding MarkCore}" Style="{StaticResource Muted}" Margin="4,0,0,0"/></StackPanel></Button>
          <TextBlock Grid.Column="5" Text="Адрес" Style="{StaticResource Muted}" VerticalAlignment="Center"/>
          <Button Grid.Column="6" Style="{StaticResource TextBlockButtonStyle}" Command="{Binding SortCmd}" CommandParameter="ping" Padding="0" HorizontalAlignment="Right"><StackPanel Orientation="Horizontal"><TextBlock Text="Пинг" Style="{StaticResource Muted}"/><TextBlock Text="{Binding MarkPing}" Style="{StaticResource Muted}" Margin="4,0,0,0"/></StackPanel></Button>
          <TextBlock Grid.Column="7" Text="Скорость" Style="{StaticResource Muted}" HorizontalAlignment="Right" VerticalAlignment="Center" Margin="0,0,6,0"/>
          <TextBlock Visibility="Collapsed" Margin="14,0,0,0" Grid.Column="8" Text="Порт" Style="{StaticResource Muted}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
          <TextBlock Visibility="Collapsed" Margin="14,0,0,0" Grid.Column="9" Text="Транспорт" Style="{StaticResource Muted}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
          <TextBlock Visibility="Collapsed" Margin="14,0,0,0" Grid.Column="10" Text="SNI" Style="{StaticResource Muted}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
          <TextBlock Visibility="Collapsed" Margin="14,0,0,0" Grid.Column="11" Text="Город" Style="{StaticResource Muted}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
          <TextBlock Visibility="Collapsed" Margin="14,0,0,0" Grid.Column="12" Text="Группа" Style="{StaticResource Muted}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
          <TextBlock Visibility="Collapsed" Margin="14,0,0,0" Grid.Column="13" Text="Что открывается" Style="{StaticResource Muted}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
        </Grid>
        <Rectangle Grid.Row="1" Height="1" Fill="#22808080" VerticalAlignment="Bottom" Margin="10,0,10,0" IsHitTestVisible="False"/>
        <ListView x:Name="Table" Grid.Row="2" ItemsSource="{Binding Rows}" SelectedItem="{Binding SelectedRow, Mode=TwoWay}" SelectionMode="Extended">
          <ListView.ItemContainerStyle><Style TargetType="ListViewItem"><Setter Property="MinHeight" Value="28"/><Setter Property="Padding" Value="10,0,10,0"/><Setter Property="HorizontalContentAlignment" Value="Stretch"/></Style></ListView.ItemContainerStyle>
          <ListView.ItemTemplate><DataTemplate>
            <Grid Height="28">
              <Grid Visibility="{Vis IsHeader}" Margin="{Brush IndentConv Depth}">
                <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                <Button Command="{Binding ToggleCmd}" Background="Transparent" BorderThickness="0" Padding="2,4"><TextBlock FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" Text="{Binding Chevron}" FontSize="12"/></Button>
                <TextBlock Grid.Column="1" Text="{Binding Title}" FontWeight="SemiBold" VerticalAlignment="Center" Margin="8,0,0,0"/>
                <Border Grid.Column="2" Style="{StaticResource Pill}" VerticalAlignment="Center"><TextBlock Text="{Binding Count}" Style="{StaticResource Muted}"/></Border>
              </Grid>
              <Grid Tag="rowgrid" Visibility="{Vis NotHeader}" ctl:RowFx.State="{Binding Server.RowState}" ctl:RowFx.Progress="{Binding Server.ConnectProgress}" ToolTipService.ToolTip="{Binding Server.ConnectStage}">
                <Grid.ColumnDefinitions><ColumnDefinition Width="30"/><ColumnDefinition Width="62"/><ColumnDefinition Width="*" MinWidth="200"/><ColumnDefinition Width="128"/><ColumnDefinition Width="78"/><ColumnDefinition Width="170"/><ColumnDefinition Width="92"/><ColumnDefinition Width="104"/><ColumnDefinition Width="0"/><ColumnDefinition Width="0"/><ColumnDefinition Width="0"/><ColumnDefinition Width="0"/><ColumnDefinition Width="0"/><ColumnDefinition Width="0"/></Grid.ColumnDefinitions>
                <Border Tag="wash" Grid.ColumnSpan="14" CornerRadius="0" Opacity="0" IsHitTestVisible="False"/>
                <Border Tag="underline" Grid.ColumnSpan="14" Height="2" VerticalAlignment="Bottom" HorizontalAlignment="Stretch" CornerRadius="0" Opacity="0" IsHitTestVisible="False"/>
                <Border Tag="bar" Grid.ColumnSpan="14" Width="4" HorizontalAlignment="Left" CornerRadius="0" Margin="-10,0,0,0" Background="{Brush RowBarBrush Server.RowState}"/>
                <Button Command="{Binding DataContext.ToggleFavoriteCmd, ElementName=Table}" CommandParameter="{Binding Server}" Style="{StaticResource GhostButton}" Padding="0" MinWidth="24" MinHeight="24" Width="24" Height="24" HorizontalAlignment="Left" ToolTipService.ToolTip="В избранное / убрать из избранного"><TextBlock FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" Text="{Binding Server.Star}" Foreground="{Brush StarBrush Server.Favorite}" FontSize="16"/></Button>
                <Grid Grid.Column="1" VerticalAlignment="Center" HorizontalAlignment="Left" ToolTipService.ToolTip="{Binding Server.Country}"><Border Width="26" Height="18" CornerRadius="3" Background="#22808080"><TextBlock Text="{Binding Server.Country}" Style="{StaticResource Muted}" FontSize="10" HorizontalAlignment="Center" VerticalAlignment="Center"/></Border><Border Width="26" Height="18" CornerRadius="3" BorderThickness="1" BorderBrush="#33808080"><Image Source="{Brush FlagImage Server.Country}" Stretch="UniformToFill"/></Border></Grid>
                <StackPanel Grid.Column="2" Orientation="Horizontal" VerticalAlignment="Center" Margin="{Brush IndentConv Depth}"><TextBlock Text="{Binding Server.CurrentMark}" Foreground="#2EC27E" Margin="0,0,6,0"/><TextBlock Text="{Binding Server.Name}" TextTrimming="CharacterEllipsis"/></StackPanel>
                <Border Grid.Column="3" Style="{StaticResource Pill}" VerticalAlignment="Center" HorizontalAlignment="Left"><TextBlock Text="{Binding Server.Proto}" Style="{StaticResource Muted}"/></Border>
                <TextBlock Grid.Column="4" Text="{Binding Server.Core}" Style="{StaticResource Muted}" FontSize="13" VerticalAlignment="Center"/>
                <TextBlock Grid.Column="5" Text="{Binding Server.Address}" Style="{StaticResource Mono}" Opacity="0.75" VerticalAlignment="Center"/>
                <StackPanel Grid.Column="6" Orientation="Horizontal" HorizontalAlignment="Right" VerticalAlignment="Center"><Ellipse Width="8" Height="8" Fill="{Brush PingBrush Server.PingKind}" Margin="0,0,8,0"/><TextBlock Text="{Binding Server.PingText}" FontWeight="SemiBold" Foreground="{Brush PingBrush Server.PingKind}"/></StackPanel>
                <TextBlock Grid.Column="7" Text="{Binding Server.SpeedText}" FontWeight="SemiBold" Foreground="{Brush PingBrush Server.SpeedKind}" HorizontalAlignment="Right" VerticalAlignment="Center" Margin="0,0,6,0"/>
                <TextBlock Visibility="Collapsed" Margin="14,0,0,0" Grid.Column="8" Text="{Binding Server.Port}" Style="{StaticResource Muted}" FontSize="13" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
                <TextBlock Visibility="Collapsed" Margin="14,0,0,0" Grid.Column="9" Text="{Binding Server.Transport}" Style="{StaticResource Muted}" FontSize="13" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
                <TextBlock Visibility="Collapsed" Margin="14,0,0,0" Grid.Column="10" Text="{Binding Server.Sni}" Style="{StaticResource Mono}" Opacity="0.75" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
                <TextBlock Visibility="Collapsed" Margin="14,0,0,0" Grid.Column="11" Text="{Binding Server.City}" Style="{StaticResource Muted}" FontSize="13" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
                <TextBlock Visibility="Collapsed" Margin="14,0,0,0" Grid.Column="12" Text="{Binding Server.Group}" Style="{StaticResource Muted}" FontSize="13" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
                <TextBlock Visibility="Collapsed" Margin="14,0,0,0" Grid.Column="13" Text="{Binding Server.ServicesText}" Style="{StaticResource Muted}" FontSize="13" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
              </Grid>
            </Grid>
          </DataTemplate></ListView.ItemTemplate>
        </ListView>
      </Grid>
      </ScrollViewer>
    </Border>
    <TextBlock Grid.Row="2" Text="{Binding CountText}" Style="{StaticResource Muted}" Margin="6,10,0,0"/>
  </Grid>
</UserControl>
