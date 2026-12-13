<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:ctl="using:Kvn.Ui.Controls">
  <ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel Margin="36,12,36,28">
    <PageHeader Title="Программы" Sub="Кто пользуется соединением и сколько трафика">
      <TextBox Text="{Txt Programs.Query}" Hint="Программа или сайт" Width="230" Padding="10,6" Margin="0,0,8,0"/>
      <ComboBox ItemsSource="{Binding Programs.Sorts}" SelectedIndex="{Binding Programs.SortIndex, Mode=TwoWay}" Width="150" Margin="0,0,8,0"/>
      <ComboBox ItemsSource="{Binding Programs.Periods}" SelectedIndex="{Binding Programs.PeriodIndex, Mode=TwoWay}" Width="140"/>
    </PageHeader>
    <Grid ColumnSpacing="14" Margin="0,0,0,16">
      <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
      <Border Style="{StaticResource Card}" Padding="18,14"><Grid ColumnSpacing="14"><Grid.ColumnDefinitions><ColumnDefinition Width="40"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
        <Border Width="40" Height="40" CornerRadius="10" Background="{{R:SubtleFillColorSecondaryBrush}}"><Icon Glyph="E71D" Size="18"/></Border>
        <StackPanel Grid.Column="1" VerticalAlignment="Center"><TextBlock Text="{Binding Programs.CountText}" FontSize="20" FontWeight="SemiBold"/><TextBlock Text="за выбранный период" Style="{StaticResource Muted}" FontSize="12"/></StackPanel></Grid></Border>
      <Border Grid.Column="1" Style="{StaticResource Card}" Padding="18,14"><Grid ColumnSpacing="14"><Grid.ColumnDefinitions><ColumnDefinition Width="40"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
        <Border Width="40" Height="40" CornerRadius="10" Background="{{R:SubtleFillColorSecondaryBrush}}"><Icon Glyph="E8AB" Size="18"/></Border>
        <StackPanel Grid.Column="1" VerticalAlignment="Center"><TextBlock Text="{Binding Programs.TotalText}" FontSize="20" FontWeight="SemiBold"/><TextBlock Text="всего трафика" Style="{StaticResource Muted}" FontSize="12"/></StackPanel></Grid></Border>
      <Border Grid.Column="2" Style="{StaticResource Card}" Padding="18,14"><Grid ColumnSpacing="14"><Grid.ColumnDefinitions><ColumnDefinition Width="40"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
        <Border Width="40" Height="40" CornerRadius="10" Background="#262EC27E"><Icon Glyph="E72E" Size="18" Foreground="#2EC27E"/></Border>
        <StackPanel Grid.Column="1" VerticalAlignment="Center"><TextBlock Text="{Binding Programs.ViaVpnText}" FontSize="20" FontWeight="SemiBold"/><TextBlock Text="через VPN" Style="{StaticResource Muted}" FontSize="12"/></StackPanel></Grid></Border>
      <Border Grid.Column="3" Style="{StaticResource Card}" Padding="18,14"><Grid ColumnSpacing="14"><Grid.ColumnDefinitions><ColumnDefinition Width="40"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
        <Border Width="40" Height="40" CornerRadius="10" Background="{{R:SubtleFillColorSecondaryBrush}}"><Icon Glyph="E968" Size="18"/></Border>
        <StackPanel Grid.Column="1" VerticalAlignment="Center"><TextBlock Text="{Binding Programs.DirectText}" FontSize="20" FontWeight="SemiBold"/><TextBlock Text="напрямую, мимо VPN" Style="{StaticResource Muted}" FontSize="12"/></StackPanel></Grid></Border>
    </Grid>
    <Border Style="{StaticResource Card}" Padding="8,8">
      <StackPanel>
        <Grid Height="30" Margin="12,0,12,2" ColumnSpacing="12" Opacity="0.6">
          <Grid.ColumnDefinitions><ColumnDefinition Width="36"/><ColumnDefinition Width="*" MinWidth="150"/><ColumnDefinition Width="124"/><ColumnDefinition Width="110"/><ColumnDefinition Width="146"/><ColumnDefinition Width="80"/><ColumnDefinition Width="80"/><ColumnDefinition Width="84"/><ColumnDefinition Width="16"/></Grid.ColumnDefinitions>
          <TextBlock Grid.Column="1" Text="Программа" FontSize="12" VerticalAlignment="Center"/>
          <TextBlock Grid.Column="2" Text="Маршрут" FontSize="12" VerticalAlignment="Center"/>
          <TextBlock Grid.Column="3" Text="{Binding Programs.FourthColumn}" FontSize="12" VerticalAlignment="Center"/>
          <TextBlock Grid.Column="4" Text="Доля трафика" FontSize="12" VerticalAlignment="Center"/>
          <TextBlock Grid.Column="5" Text="Загрузка" FontSize="12" VerticalAlignment="Center" HorizontalAlignment="Right"/>
          <TextBlock Grid.Column="6" Text="Отдача" FontSize="12" VerticalAlignment="Center" HorizontalAlignment="Right"/>
          <TextBlock Grid.Column="7" Text="Всего" FontSize="12" VerticalAlignment="Center" HorizontalAlignment="Right"/>
        </Grid>
        <Border Height="1" Background="{{R:DividerStrokeColorDefaultBrush}}" Margin="12,0,12,4"/>
        <TextBlock Text="{Binding Programs.EmptyText}" Style="{StaticResource Muted}" Visibility="{Vis Programs.NoItems}" Margin="16,18" TextWrapping="Wrap"/>
        <ItemsControl ItemsSource="{Binding Programs.Items}">
          <ItemsControl.ItemTemplate><DataTemplate>
            <StackPanel>
              <Button Command="{Binding ToggleCmd}" Background="Transparent" BorderThickness="0" HorizontalAlignment="Stretch" HorizontalContentAlignment="Stretch" Padding="12,8" CornerRadius="8">
                <Grid ColumnSpacing="12">
                  <Grid.ColumnDefinitions><ColumnDefinition Width="36"/><ColumnDefinition Width="*" MinWidth="150"/><ColumnDefinition Width="124"/><ColumnDefinition Width="110"/><ColumnDefinition Width="146"/><ColumnDefinition Width="80"/><ColumnDefinition Width="80"/><ColumnDefinition Width="84"/><ColumnDefinition Width="16"/></Grid.ColumnDefinitions>
                  <Grid Width="36" Height="36">
                    <ctl:ProgramIcon Path="{Binding Path}" Letter="{Binding Letter}" Width="32" Height="32" HorizontalAlignment="Center" VerticalAlignment="Center"/>
                    <Ellipse Width="10" Height="10" Fill="#2EC27E" Stroke="{{R:CardBackgroundFillColorDefaultBrush}}" StrokeThickness="2" HorizontalAlignment="Right" VerticalAlignment="Bottom" Visibility="{Vis Active}"/>
                  </Grid>
                  <StackPanel Grid.Column="1" VerticalAlignment="Center">
                    <TextBlock Text="{Binding Title}" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/>
                    <TextBlock Text="{Binding TopHost}" Style="{StaticResource Muted}" FontSize="12" TextTrimming="CharacterEllipsis"/>
                  </StackPanel>
                  <Border Grid.Column="2" Style="{StaticResource Pill}" HorizontalAlignment="Left" VerticalAlignment="Center"><StackPanel Orientation="Horizontal" Spacing="7"><Ellipse Width="8" Height="8" Fill="{Brush PingBrush RouteKind}" VerticalAlignment="Center"/><TextBlock Text="{Binding RouteText}" FontSize="12" TextTrimming="CharacterEllipsis"/></StackPanel></Border>
                  <StackPanel Grid.Column="3" VerticalAlignment="Center">
                    <TextBlock Text="{Binding SpeedText}" FontWeight="SemiBold" Visibility="{Vis Live}"/>
                    <TextBlock Text="{Binding Connections}" Style="{StaticResource Muted}" FontSize="12" Visibility="{Vis Live}"/>
                    <TextBlock Text="{Binding LastSeen}" Style="{StaticResource Muted}" FontSize="12" TextWrapping="Wrap"/>
                  </StackPanel>
                  <Grid Grid.Column="4" VerticalAlignment="Center" ColumnSpacing="8"><Grid.ColumnDefinitions><ColumnDefinition Width="96"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
                    <Border Height="6" CornerRadius="3" Background="{{R:SubtleFillColorSecondaryBrush}}"/>
                    <Border Height="6" CornerRadius="3" Width="{Binding ShareWidth}" HorizontalAlignment="Left" Background="{{R:AccentFillColorDefaultBrush}}"/>
                    <TextBlock Grid.Column="1" Text="{Binding ShareText}" Style="{StaticResource Muted}" FontSize="12" VerticalAlignment="Center"/>
                  </Grid>
                  <TextBlock Grid.Column="5" Text="{Binding DownText}" Foreground="#2EC27E" VerticalAlignment="Center" HorizontalAlignment="Right"/>
                  <TextBlock Grid.Column="6" Text="{Binding UpText}" VerticalAlignment="Center" HorizontalAlignment="Right"/>
                  <TextBlock Grid.Column="7" Text="{Binding TotalText}" FontWeight="SemiBold" VerticalAlignment="Center" HorizontalAlignment="Right"/>
                  <FontIcon Grid.Column="8" Glyph="&#xE70D;" FontSize="11" Opacity="0.55" VerticalAlignment="Center" Visibility="{Vis Collapsed}"/>
                  <FontIcon Grid.Column="8" Glyph="&#xE70E;" FontSize="11" Opacity="0.55" VerticalAlignment="Center" Visibility="{Vis Expanded}"/>
                </Grid>
              </Button>
              <Border Visibility="{Vis Expanded}" Margin="62,0,12,10" Padding="16,12" CornerRadius="10" Background="{{R:SubtleFillColorTertiaryBrush}}">
                <StackPanel Spacing="6">
                  <StackPanel Visibility="{Vis HasDayBars}" Spacing="6" Margin="0,0,0,10">
                    <Grid><TextBlock Text="По дням" Style="{StaticResource Muted}" FontSize="12"/><TextBlock Text="{Binding PeakText}" Style="{StaticResource Muted}" FontSize="12" HorizontalAlignment="Right"/></Grid>
                    <ctl:DayBarsChart Bars="{Binding DayBars}" ChartHeight="150"/>
                  </StackPanel>
                  <TextBlock Text="Куда ходит" Style="{StaticResource Muted}" FontSize="12"/>
                  <TextBlock Text="Сайтов пока нет: появятся, когда программа откроет соединения" Style="{StaticResource Muted}" FontSize="12" Visibility="{NotVis HasHosts}"/>
                  <ItemsControl ItemsSource="{Binding Hosts}">
                    <ItemsControl.ItemTemplate><DataTemplate>
                      <Grid ColumnSpacing="12" Height="26"><Grid.ColumnDefinitions><ColumnDefinition Width="*" MinWidth="200"/><ColumnDefinition Width="170"/><ColumnDefinition Width="90"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                        <TextBlock Text="{Binding Host}" Style="{StaticResource Mono}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis" IsTextSelectionEnabled="True" ToolTipService.ToolTip="Выделите и нажмите Ctrl+C или кнопку справа"/>
                        <Button Grid.Column="3" Command="{Binding CopyCmd}" Padding="6,3" MinWidth="0" MinHeight="0" CornerRadius="6" Background="Transparent" BorderThickness="0" VerticalAlignment="Center" ToolTipService.ToolTip="Скопировать адрес" AutomationProperties.Name="Скопировать адрес"><Icon Glyph="E8C8" Size="12"/></Button>
                        <Grid Grid.Column="1" VerticalAlignment="Center"><Border Height="4" CornerRadius="2" Background="{{R:SubtleFillColorSecondaryBrush}}"/><Border Height="4" CornerRadius="2" Width="{Binding BarWidth}" HorizontalAlignment="Left" Background="{{R:AccentFillColorDefaultBrush}}" Opacity="0.75"/></Grid>
                        <TextBlock Grid.Column="2" Text="{Binding Bytes}" Style="{StaticResource Muted}" FontSize="12" VerticalAlignment="Center" HorizontalAlignment="Right"/>
                      </Grid>
                    </DataTemplate></ItemsControl.ItemTemplate>
                  </ItemsControl>
                  <Grid Margin="0,6,0,0" ColumnSpacing="8"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                    <TextBlock Text="{Binding Path}" Style="{StaticResource Muted}" FontSize="11" TextTrimming="CharacterEllipsis" VerticalAlignment="Center"/>
                    <Button Grid.Column="1" Command="{Binding RevealCmd}" Visibility="{Vis HasPath}" Padding="10,4" CornerRadius="6"><StackPanel Orientation="Horizontal" Spacing="6"><Icon Glyph="E838" Size="12"/><TextBlock Text="Показать файл" FontSize="12"/></StackPanel></Button>
                    <Button Grid.Column="2" Command="{Binding VpnCmd}" Padding="10,4" CornerRadius="6"><StackPanel Orientation="Horizontal" Spacing="6"><Icon Glyph="E72E" Size="12"/><TextBlock Text="Всегда через VPN" FontSize="12"/></StackPanel></Button>
                    <Button Grid.Column="3" Command="{Binding DirectCmd}" Padding="10,4" CornerRadius="6"><StackPanel Orientation="Horizontal" Spacing="6"><Icon Glyph="E968" Size="12"/><TextBlock Text="Всегда напрямую" FontSize="12"/></StackPanel></Button>
                  </Grid>
                </StackPanel>
              </Border>
            </StackPanel>
          </DataTemplate></ItemsControl.ItemTemplate>
        </ItemsControl>
      </StackPanel>
    </Border>
  </StackPanel></ScrollViewer>
</UserControl>
