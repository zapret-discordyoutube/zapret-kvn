<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:ctl="using:Kvn.Ui.Controls" xmlns:core="using:Kvn.Core">
  <Grid>
    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
    <StackPanel Grid.Row="0" Spacing="0">
    <Grid Margin="20,12,16,8">
      <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
      <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
      <StackPanel Orientation="Horizontal" VerticalAlignment="Center" Spacing="8"><TextBlock Text="Серверы" FontSize="24" FontWeight="SemiBold" VerticalAlignment="Center"/><TextBlock Text="{Binding CountText}" Style="{StaticResource Muted}" VerticalAlignment="Center" Margin="0,8,0,0"/></StackPanel>
      <StackPanel Grid.Column="1" Orientation="Horizontal" Spacing="2" VerticalAlignment="Center">
        <ToggleButton Style="{StaticResource ChipToggle}" IsChecked="{Binding FavOnly, Mode=TwoWay}" AutomationProperties.Name="Избранные" ToolTipService.ToolTip="Только избранные"><StackPanel Orientation="Horizontal" Spacing="8"><Icon Glyph="E734" Size="14"/><TextBlock Text="Избранные"/></StackPanel></ToggleButton>
        <Button x:Name="ViewBtn" Style="{StaticResource GhostButton}" Padding="10,0" Height="34" ToolTipService.ToolTip="Группировка, сортировка и фильтры"><StackPanel Orientation="Horizontal" Spacing="8"><Icon Glyph="E71D" Size="14"/><TextBlock Text="Вид"/></StackPanel></Button>
        <ToggleButton x:Name="FoldersBtn" Style="{StaticResource ChipToggle}" IsChecked="{Binding Cfg.FoldersOn, Mode=TwoWay}" AutomationProperties.Name="Папки" AutomationProperties.HelpText="Открывать группы серверов по одной странице" ToolTipService.ToolTip="Папки: открывать группы по одной странице"><StackPanel Orientation="Horizontal" Spacing="8"><Icon Glyph="E8B7" Size="14"/><TextBlock Text="Папки"/></StackPanel></ToggleButton>
        <Rectangle Width="1" Height="20" Fill="#33808080" Margin="4,0"/>
        <Button Style="{StaticResource GhostButton}" Command="{Binding PingAllCmd}" Padding="10,0" Height="34" ToolTipService.ToolTip="Измерить отклик серверов: выбранных, если выбрано несколько, иначе всех (Ctrl+R)"><StackPanel Orientation="Horizontal" Spacing="8"><Icon Glyph="E9D9" Size="14"/><TextBlock Text="{Binding PingAllText}"/></StackPanel></Button>
        <Button Style="{StaticResource GhostButton}" Command="{Binding FindWorkingCmd}" Padding="10,0" Height="34" ToolTipService.ToolTip="Тихо проверить серверы с этого компьютера и показать те, что работают. Подключаетесь вы сами (Ctrl+E)"><StackPanel Orientation="Horizontal" Spacing="8"><Icon Glyph="E721" Size="14"/><TextBlock Text="Найти рабочий"/></StackPanel></Button>
        <Button Style="{StaticResource GhostButton}" Command="{Binding SpeedAllCmd}" Padding="10,0" Height="34" ToolTipService.ToolTip="Измерить скорость серверов (Ctrl+T)"><StackPanel Orientation="Horizontal" Spacing="8"><Icon Glyph="E945" Size="14"/><TextBlock Text="{Binding SpeedAllText}"/></StackPanel></Button>
        <Rectangle Width="1" Height="20" Fill="#33808080" Margin="4,0"/>
        <Button Style="{StaticResource PrimaryButton}" Command="{Binding AddServerCmd}" Padding="14,0" Height="34"><StackPanel Orientation="Horizontal"><Icon Glyph="E710" Size="13" Margin="0,0,8,0" VerticalAlignment="Center"/><TextBlock Text="Добавить"/></StackPanel></Button>
        <Button x:Name="MoreBtn" Style="{StaticResource GhostButton}" AutomationProperties.Name="Ещё" ToolTipService.ToolTip="Ещё"><Icon Glyph="E712" Size="16"/></Button>
      </StackPanel>
      <Grid Grid.Row="1" Grid.ColumnSpan="2" Margin="0,10,0,0">
        <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
        <TextBox x:Name="FilterBox" Text="{Txt Search}" Hint="Поиск по серверам: имя, провайдер, протокол, адрес" ToolTipService.ToolTip="Ищет по имени, провайдеру, протоколу и адресу"/>
        <StackPanel Grid.Column="1" Orientation="Horizontal" Spacing="2" Margin="8,0,0,0" VerticalAlignment="Center">
          <Button Style="{StaticResource GhostButton}" Command="{Binding CollapseAllCmd}" Visibility="{Vis Cfg.IsTree}" Padding="10,0" Height="34" AutomationProperties.Name="Свернуть все группы" ToolTipService.ToolTip="Свернуть все группы"><Icon Glyph="E70D" Size="14"/></Button>
          <Button Style="{StaticResource GhostButton}" Command="{Binding ExpandAllCmd}" Visibility="{Vis Cfg.IsTree}" Padding="10,0" Height="34" AutomationProperties.Name="Развернуть все группы" ToolTipService.ToolTip="Развернуть все группы"><Icon Glyph="E70E" Size="14"/></Button>
        </StackPanel>
        <ComboBox Grid.Column="2" ItemsSource="{Binding ProtoNames}" SelectedIndex="{Binding ProtoFilter, Mode=TwoWay}" Width="170" Margin="8,0,0,0"/>
      </Grid>
    </Grid>
      <TextBlock Text="{Binding MarksFrom}" Visibility="{Vis HasMarksFrom}" Style="{StaticResource Muted}" Margin="20,0,16,8"/>
      <ItemsControl ItemsSource="{Binding Chips}" Visibility="{Vis HasChips}" Margin="20,0,16,8">
        <ItemsControl.ItemsPanel><ItemsPanelTemplate><StackPanel Orientation="Horizontal" Spacing="6"/></ItemsPanelTemplate></ItemsControl.ItemsPanel>
        <ItemsControl.ItemTemplate><DataTemplate>
          <Border CornerRadius="14" Background="#2A808080" Padding="12,3,4,3"><StackPanel Orientation="Horizontal" Spacing="4"><TextBlock Text="{Binding Text}" VerticalAlignment="Center" FontSize="12"/><Button Command="{Binding Clear}" Style="{StaticResource GhostButton}" Padding="0" MinWidth="22" MinHeight="22" Width="22" Height="22" ToolTipService.ToolTip="Убрать фильтр"><Icon Glyph="E711" Size="10"/></Button></StackPanel></Border>
        </DataTemplate></ItemsControl.ItemTemplate>
      </ItemsControl>
    </StackPanel>
      <StackPanel Grid.Row="1" Visibility="{Vis Cfg.IsPages}" Margin="16,12,16,0" Spacing="10">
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
            <Button Command="{Binding DataContext.OpenGroupCmd, ElementName=Table}" CommandParameter="{Binding}" Width="196" Height="44" Padding="10,4" HorizontalContentAlignment="Stretch" VerticalContentAlignment="Center" CornerRadius="8" ToolTipService.ToolTip="{Binding Summary}">
              <Grid ColumnSpacing="10">
                <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                <Border Width="28" Height="20" CornerRadius="3" BorderThickness="1" BorderBrush="#33808080" Visibility="{Vis HasFlag}" VerticalAlignment="Center"><Image Source="{Brush FlagImage FlagCode}" Stretch="UniformToFill"/></Border>
                <Border Width="28" Height="28" CornerRadius="7" Background="#22808080" Visibility="{Vis NoFlag}" VerticalAlignment="Center"><Icon Glyph="E8B7" Size="14"/></Border>
                <TextBlock Grid.Column="1" Text="{Binding Title}" FontWeight="SemiBold" TextTrimming="CharacterEllipsis" VerticalAlignment="Center"/>
                <StackPanel Grid.Column="2" Orientation="Horizontal" Spacing="6" VerticalAlignment="Center"><Ellipse Width="7" Height="7" Fill="#2EC27E" Visibility="{Vis HasConnected}"/><Border Style="{StaticResource Pill}"><TextBlock Text="{Binding CountText}" Style="{StaticResource Muted}"/></Border></StackPanel>
              </Grid>
            </Button>
          </DataTemplate></GridView.ItemTemplate>
        </GridView>
      </StackPanel>
    <Border Grid.Row="2" Background="Transparent" BorderThickness="0" Padding="0">
      <Grid x:Name="TableBox">
        <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
        <Grid x:Name="HeaderGrid" Grid.Row="1" Margin="16,8,16,6" Background="Transparent" ToolTipService.ToolTip="Правый щелчок — выбрать столбцы. Граница столбца — потянуть, чтобы изменить ширину">
          <Grid.ColumnDefinitions><ColumnDefinition Width="30"/><ColumnDefinition Width="40"/><ColumnDefinition Width="*" MinWidth="140"/><ColumnDefinition Width="128"/><ColumnDefinition Width="78"/><ColumnDefinition Width="170"/><ColumnDefinition Width="92"/><ColumnDefinition Width="104"/><ColumnDefinition Width="104"/><ColumnDefinition Width="0"/><ColumnDefinition Width="0"/><ColumnDefinition Width="0"/><ColumnDefinition Width="0"/><ColumnDefinition Width="0"/><ColumnDefinition Width="0"/><ColumnDefinition Width="0"/></Grid.ColumnDefinitions>
          <TextBlock Grid.Column="0" Text="" Style="{StaticResource Muted}"/>
          <Button Grid.Column="1" Style="{StaticResource TextBlockButtonStyle}" Command="{Binding SortCmd}" CommandParameter="country" Padding="0" AutomationProperties.Name="Страна" ToolTipService.ToolTip="Страна: сортировать по стране"><StackPanel Orientation="Horizontal"><Icon Glyph="E774" Size="12" Opacity="0.7"/><TextBlock Text="{Binding MarkCountry}" Style="{StaticResource Muted}" Margin="4,0,0,0"/></StackPanel></Button>
          <Button Grid.Column="2" Style="{StaticResource TextBlockButtonStyle}" Command="{Binding SortCmd}" CommandParameter="name" Padding="0"><StackPanel Orientation="Horizontal"><TextBlock Text="Название" Style="{StaticResource Muted}"/><TextBlock Text="{Binding MarkName}" Style="{StaticResource Muted}" Margin="4,0,0,0"/></StackPanel></Button>
          <Button Grid.Column="3" Style="{StaticResource TextBlockButtonStyle}" Command="{Binding SortCmd}" CommandParameter="proto" Padding="0"><StackPanel Orientation="Horizontal"><TextBlock Text="Протокол" Style="{StaticResource Muted}"/><TextBlock Text="{Binding MarkProto}" Style="{StaticResource Muted}" Margin="4,0,0,0"/></StackPanel></Button>
          <Button Grid.Column="4" Style="{StaticResource TextBlockButtonStyle}" Command="{Binding SortCmd}" CommandParameter="core" Padding="0"><StackPanel Orientation="Horizontal"><TextBlock Text="Ядро" Style="{StaticResource Muted}"/><TextBlock Text="{Binding MarkCore}" Style="{StaticResource Muted}" Margin="4,0,0,0"/></StackPanel></Button>
          <TextBlock Grid.Column="5" Text="Адрес" Style="{StaticResource Muted}" VerticalAlignment="Center"/>
          <Button Grid.Column="6" Style="{StaticResource TextBlockButtonStyle}" Command="{Binding SortCmd}" CommandParameter="ping" Padding="0" HorizontalAlignment="Right"><StackPanel Orientation="Horizontal"><TextBlock Text="Пинг" Style="{StaticResource Muted}"/><TextBlock Text="{Binding MarkPing}" Style="{StaticResource Muted}" Margin="4,0,0,0"/></StackPanel></Button>
          <TextBlock Visibility="Collapsed" Margin="14,0,0,0" Grid.Column="7" Text="До сервера" Style="{StaticResource Muted}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
          <Button Grid.Column="8" Style="{StaticResource TextBlockButtonStyle}" Command="{Binding SortCmd}" CommandParameter="speed" Padding="0" HorizontalAlignment="Right" Margin="0,0,6,0" ToolTipService.ToolTip="Сортировать по скорости: сначала быстрые"><StackPanel Orientation="Horizontal"><TextBlock Text="Скорость" Style="{StaticResource Muted}"/><TextBlock Text="{Binding MarkSpeed}" Style="{StaticResource Muted}" Margin="4,0,0,0"/></StackPanel></Button>
          <TextBlock Visibility="Collapsed" Margin="14,0,0,0" Grid.Column="9" Text="Порт" Style="{StaticResource Muted}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
          <TextBlock Visibility="Collapsed" Margin="14,0,0,0" Grid.Column="10" Text="Транспорт" Style="{StaticResource Muted}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
          <TextBlock Visibility="Collapsed" Margin="14,0,0,0" Grid.Column="11" Text="SNI" Style="{StaticResource Muted}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
          <TextBlock Visibility="Collapsed" Margin="14,0,0,0" Grid.Column="12" Text="Город" Style="{StaticResource Muted}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
          <TextBlock Visibility="Collapsed" Margin="14,0,0,0" Grid.Column="13" Text="Группа" Style="{StaticResource Muted}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
          <TextBlock Visibility="Collapsed" Margin="14,0,0,0" Grid.Column="14" Text="Что открывается" Style="{StaticResource Muted}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
          <TextBlock Margin="14,0,0,0" Grid.Column="15" Text="Стабильность" Style="{StaticResource Muted}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis" ToolTipService.ToolTip="Сколько в среднем держится соединение с этим сервером (сеансы за последнюю неделю)"/>
        </Grid>
        <Rectangle Grid.Row="1" Height="1" Fill="#22808080" VerticalAlignment="Bottom" Margin="0" IsHitTestVisible="False"/>
        <ListView x:Name="Table" Grid.Row="2" ItemsSource="{Binding Rows}" SelectedItem="{Binding SelectedRow, Mode=TwoWay}" SelectionMode="Extended">
          <!-- The selected row (owner 2026-12-01: the default one was a heavy grey box with an accent pill, "ugly and tacky"): a soft tint of the accent colour, no pill, no focus frame; the hover is a faint veil. -->
          <ListView.Resources>
            <SolidColorBrush x:Key="ListViewItemBackgroundSelected" Color="{ThemeResource SystemAccentColor}" Opacity="0.16"/>
            <SolidColorBrush x:Key="ListViewItemBackgroundSelectedPointerOver" Color="{ThemeResource SystemAccentColor}" Opacity="0.22"/>
            <SolidColorBrush x:Key="ListViewItemBackgroundSelectedPressed" Color="{ThemeResource SystemAccentColor}" Opacity="0.26"/>
            <SolidColorBrush x:Key="ListViewItemBackgroundPointerOver" Color="#16808080"/>
            <SolidColorBrush x:Key="ListViewItemBackgroundPressed" Color="#20808080"/>
            <SolidColorBrush x:Key="ListViewItemSelectionIndicatorBrush" Color="Transparent"/>
          </ListView.Resources>
          <ListView.ItemContainerStyle><Style TargetType="ListViewItem"><Setter Property="MinHeight" Value="30"/><Setter Property="Padding" Value="8,0,8,0"/><Setter Property="HorizontalContentAlignment" Value="Stretch"/><Setter Property="UseSystemFocusVisuals" Value="False"/><Setter Property="FocusVisualPrimaryThickness" Value="0"/><Setter Property="FocusVisualSecondaryThickness" Value="0"/></Style></ListView.ItemContainerStyle>
          <ListView.ItemTemplate><DataTemplate x:DataType="core:ServerRow">
            <Grid Height="30">
              <Border CornerRadius="6" Margin="0,1" Background="#1E808080" Visibility="{XVisT NotHeader}" IsHitTestVisible="False"/>
              <Grid Visibility="{XVisT IsHeader}" Margin="8,0"><Grid Margin="{XBrushT IndentConv Depth}">
                <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                <Button Command="{XT ToggleCmd}" Background="Transparent" BorderThickness="0" Padding="2,4" AutomationProperties.Name="Свернуть или развернуть группу"><TextBlock FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" Text="{XB Chevron}" FontSize="12"/></Button>
                <TextBlock Grid.Column="1" Text="{XT Title}" FontWeight="SemiBold" VerticalAlignment="Center" Margin="8,0,0,0"/>
                <Border Grid.Column="2" Style="{StaticResource Pill}" VerticalAlignment="Center"><TextBlock Text="{XT Count}" Style="{StaticResource Muted}"/></Border>
              </Grid></Grid>
              <Grid Tag="rowgrid" Margin="8,0" Visibility="{XVisT NotHeader}" ctl:RowFx.State="{XB Server.RowState}" ctl:RowFx.Progress="{XB Server.ConnectProgress}">
                <Grid.ColumnDefinitions><ColumnDefinition Width="30"/><ColumnDefinition Width="40"/><ColumnDefinition Width="*" MinWidth="140"/><ColumnDefinition Width="128"/><ColumnDefinition Width="78"/><ColumnDefinition Width="170"/><ColumnDefinition Width="92"/><ColumnDefinition Width="104"/><ColumnDefinition Width="104"/><ColumnDefinition Width="0"/><ColumnDefinition Width="0"/><ColumnDefinition Width="0"/><ColumnDefinition Width="0"/><ColumnDefinition Width="0"/><ColumnDefinition Width="0"/><ColumnDefinition Width="0"/></Grid.ColumnDefinitions>
                <Button Command="{XB Server.ToggleCmd}" Style="{StaticResource StarButton}" Width="24" Height="24" HorizontalAlignment="Left" AutomationProperties.Name="В избранное / убрать из избранного"><TextBlock FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" Text="{XB Server.Star}" Foreground="{XBrush StarBrush Server.Favorite}" FontSize="16"/></Button>
                <Grid Grid.Column="1" VerticalAlignment="Center" HorizontalAlignment="Left"><Border Width="22" Height="15" CornerRadius="3" Background="#22808080"><TextBlock Text="{XT Server.Country}" Style="{StaticResource Muted}" FontSize="10" HorizontalAlignment="Center" VerticalAlignment="Center"/></Border><Border Width="22" Height="15" CornerRadius="3" BorderThickness="1" BorderBrush="#33808080"><Image Source="{XBrushT FlagImage Server.Country}" Stretch="UniformToFill"/></Border></Grid>
                <Grid Grid.Column="2" VerticalAlignment="Center" Padding="0,0,8,0"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><TextBlock Text="{XB Server.CurrentMark}" Foreground="#2EC27E" Margin="0,0,6,0"/><TextBlock Grid.Column="1" Text="&#xEB90;" FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" FontSize="14" Foreground="#E5484D" VerticalAlignment="Center" Margin="0,1,7,0" Visibility="{XBrush Vis Server.IsDead}" ToolTipService.ToolTip="{XB Server.DeadNote}" AutomationProperties.Name="Не подключается с этого компьютера"/><StackPanel Grid.Column="2" VerticalAlignment="Center"><TextBlock Text="{XT Server.Name}" TextTrimming="CharacterEllipsis"/><TextBlock Text="{XB Server.NoteShort}" FontSize="11" Opacity="0.65" Margin="0,-1,0,0" TextTrimming="CharacterEllipsis" Visibility="{XVis Server.HasNote}" ToolTipService.ToolTip="{XB Server.NoteFull}"/></StackPanel><TextBlock Grid.Column="3" Tag="service-mark" Text="{XB Server.ServiceWord}" FontSize="12" FontWeight="SemiBold" Foreground="{XBrush PingBrush Server.ServiceKind}" VerticalAlignment="Center" Margin="10,0,0,0" Visibility="{XVis Server.HasServiceMark}" ToolTipService.ToolTip="{XB Server.ServiceNote}"/></Grid>
                <Border Grid.Column="3" Style="{StaticResource Pill}" VerticalAlignment="Center" HorizontalAlignment="Left"><TextBlock Text="{XT Server.Proto}" TextTrimming="CharacterEllipsis" Style="{StaticResource Muted}"/></Border>
                <TextBlock Grid.Column="4" Text="{XT Server.Core}" Style="{StaticResource Muted}" FontSize="13" VerticalAlignment="Center"/>
                <TextBlock Tag="addr" Grid.Column="5" Grid.ColumnSpan="{XB Server.AddressSpan}" Text="{XT Server.Address}" Style="{StaticResource Mono}" Opacity="0.75" VerticalAlignment="Center" TextTrimming="CharacterEllipsis" ToolTipService.ToolTip="{XT Server.Address}"/>
                <StackPanel Grid.Column="6" Orientation="Horizontal" HorizontalAlignment="Right" VerticalAlignment="Center"><Ellipse Width="8" Height="8" Fill="{XBrush PingBrush Server.PingKind}" Margin="0,0,8,0" Visibility="{XVis Server.HasPing}"/><StackPanel VerticalAlignment="Center"><TextBlock Text="{XB Server.PingText}" FontWeight="SemiBold" HorizontalAlignment="Right" Foreground="{XBrush PingBrush Server.PingKind}"/><TextBlock Text="{XB Server.PingSubText}" FontSize="9" Opacity="0.7" HorizontalAlignment="Right" Margin="0,-2,0,0" Visibility="{XVis Server.HasPingSub}" ToolTipService.ToolTip="{x:Bind Server.PingMethod}"/></StackPanel></StackPanel>
                <TextBlock Grid.Column="8" Text="{XB Server.SpeedText}" FontWeight="SemiBold" Foreground="{XBrush PingBrush Server.SpeedKind}" HorizontalAlignment="Right" VerticalAlignment="Center" Margin="0,0,6,0"/>
              </Grid>
            </Grid>
          </DataTemplate></ListView.ItemTemplate>
        </ListView>
      </Grid>
    </Border>
  </Grid>
</UserControl>
