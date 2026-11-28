<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:ctl="using:Kvn.Ui.Controls">
  <ScrollViewer VerticalScrollBarVisibility="Auto">
    <StackPanel Margin="36,16,36,24">
      <PageHeader Title="Панель" Sub="Состояние подключения и трафик в реальном времени"/>
      <Border x:Name="CardScene" Style="{StaticResource Card}" Padding="0" Margin="0,0,0,16">
        <StackPanel>
          <ctl:ConnectionScene x:Name="Scene"/>
          <Grid Margin="36,0,36,22" ColumnSpacing="16">
            <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
            <StackPanel HorizontalAlignment="Left" Spacing="2"><TextBlock Text="Режим" Style="{StaticResource Muted}"/><TextBlock Text="{Binding ModeText}" FontSize="16" FontWeight="SemiBold"/><TextBlock Text="{Binding ModeHint}" Style="{StaticResource Muted}" FontSize="12"/></StackPanel>
            <StackPanel Grid.Column="1" HorizontalAlignment="Center" Spacing="2"><TextBlock Text="{Binding StateText}" Style="{StaticResource Muted}" HorizontalAlignment="Center"/><TextBlock Text="{Binding Uptime}" FontSize="34" FontWeight="SemiBold" HorizontalAlignment="Center" Visibility="{Vis IsOn}"/></StackPanel>
            <StackPanel Grid.Column="2" HorizontalAlignment="Right" Spacing="2"><TextBlock Text="Сервер" Style="{StaticResource Muted}" HorizontalAlignment="Right"/><TextBlock Text="{Binding ServerLine}" FontSize="16" FontWeight="SemiBold" HorizontalAlignment="Right" TextTrimming="CharacterEllipsis"/><TextBlock Text="{Binding PingNowText}" Style="{StaticResource Muted}" FontSize="12" HorizontalAlignment="Right"/></StackPanel>
          </Grid>
          <StackPanel Margin="36,0,36,22" Visibility="{Vis HasDiagnosis}" Spacing="8">
            <TextBlock Text="{Binding DiagnosisText}" TextWrapping="Wrap"/>
            <Button Content="{Binding ReportButtonText}" Command="{Binding SendReportCmd}" IsEnabled="{Binding CanSendReport}" Visibility="{Vis ShowReportButton}" HorizontalAlignment="Left" Padding="18,7"/>
            <TextBlock Text="{Binding ReportNote}" Visibility="{Vis HasReportNote}" Style="{StaticResource Muted}" TextWrapping="Wrap"/>
          </StackPanel>
        </StackPanel>
      </Border>
      <Grid>
        <Grid.ColumnDefinitions><ColumnDefinition Width="380"/><ColumnDefinition Width="16"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
        <StackPanel>
        <Border x:Name="CardQuick" Style="{StaticResource Card}" Padding="18,16">
          <StackPanel>
            <TextBlock Text="Режим" Style="{StaticResource Section}" Margin="0,0,0,6"/>
            <Grid Margin="0,6"><TextBlock Text="Весь трафик через туннель (TUN)" VerticalAlignment="Center"/><Toggle Bind="Cfg.Tun" HorizontalAlignment="Right"/></Grid>
            <TextBlock Text="Выключено: приложения используют системный прокси. Режим применяется при следующем подключении." Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="0,4,0,0"/>
            <TextBlock Text="Локальный прокси" Style="{StaticResource Section}" Margin="0,16,0,6"/>
            <Grid ColumnSpacing="10" RowSpacing="6"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
              <TextBlock Text="SOCKS5" Style="{StaticResource Muted}" VerticalAlignment="Center" MinWidth="52"/><TextBlock Grid.Column="1" Text="{Binding ProxySocksText}" Style="{StaticResource Mono}" VerticalAlignment="Center"/><Button Grid.Column="2" Command="{Binding CopySocksCmd}" Style="{StaticResource GhostButton}" Padding="0" MinWidth="30" MinHeight="30" ToolTipService.ToolTip="Копировать"><Icon Glyph="E8C8" Size="13"/></Button>
              <TextBlock Grid.Row="1" Text="HTTP" Style="{StaticResource Muted}" VerticalAlignment="Center"/><TextBlock Grid.Row="1" Grid.Column="1" Text="{Binding ProxyHttpText}" Style="{StaticResource Mono}" VerticalAlignment="Center"/><Button Grid.Row="1" Grid.Column="2" Command="{Binding CopyHttpCmd}" Style="{StaticResource GhostButton}" Padding="0" MinWidth="30" MinHeight="30" ToolTipService.ToolTip="Копировать"><Icon Glyph="E8C8" Size="13"/></Button>
            </Grid>
            <TextBlock Text="{Binding ProxyNote}" Style="{StaticResource Muted}" FontSize="12" TextWrapping="Wrap" Margin="0,6,0,0"/>
          </StackPanel>
        </Border>
          <Border x:Name="CardLog" Style="{StaticResource Card}" Padding="18,14" Margin="0,16,0,0">
            <StackPanel>
              <TextBlock Text="Последние события" Style="{StaticResource Section}" Margin="0,0,0,6"/>
              <ItemsControl ItemsSource="{Binding RecentLog}"><ItemsControl.ItemTemplate><DataTemplate>
                <StackPanel Orientation="Horizontal" Margin="0,3"><TextBlock Text="{Binding Time}" Style="{StaticResource Mono}" Opacity="0.6" Margin="0,0,10,0"/><TextBlock Text="{Binding Text}" Style="{StaticResource Mono}" TextTrimming="CharacterEllipsis"/></StackPanel>
              </DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
            </StackPanel>
          </Border>
        </StackPanel>
        <StackPanel Grid.Column="2">
          <Border x:Name="CardSpeed" Style="{StaticResource Card}" ToolTipService.ToolTip="Нажмите, чтобы открыть график на весь экран">
            <StackPanel>
              <Grid>
                <StackPanel Orientation="Horizontal">
                  <StackPanel Margin="0,0,34,0"><TextBlock Text="Загрузка, Мбит/с" Style="{StaticResource Muted}"/><TextBlock Text="{Binding DownText}" FontSize="34" FontWeight="SemiBold"/><TextBlock Text="{Binding PeakDownLine}" Style="{StaticResource Muted}"/></StackPanel>
                  <StackPanel><TextBlock Text="Отдача, Мбит/с" Style="{StaticResource Muted}"/><TextBlock Text="{Binding UpText}" FontSize="34" FontWeight="SemiBold" Foreground="#2EC27E"/><TextBlock Text="{Binding PeakUpLine}" Style="{StaticResource Muted}"/></StackPanel>
                </StackPanel>
                <StackPanel Orientation="Horizontal" HorizontalAlignment="Right" VerticalAlignment="Top"><Border Style="{StaticResource Pill}"><TextBlock Text="{Binding CurrentCore}" Style="{StaticResource Muted}"/></Border><Icon Glyph="E740" Size="15" Margin="12,0,0,0" Opacity="0.65" VerticalAlignment="Center"/></StackPanel>
              </Grid>
              <ctl:TrafficChart x:Name="MiniChart" Height="130" Margin="0,10,0,6"/>
              <TextBlock Text="{Binding LaunchesLine}" Style="{StaticResource Muted}"/>
            </StackPanel>
          </Border>
          <Grid Margin="0,16,0,0">
            <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="12"/><ColumnDefinition Width="*"/><ColumnDefinition Width="12"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
            <Border x:Name="CardPing" Style="{StaticResource Card}" Padding="14,12"><Grid ColumnSpacing="14"><Grid.ColumnDefinitions><ColumnDefinition Width="40"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions><Border Width="40" Height="40" CornerRadius="10" Background="#22808080" VerticalAlignment="Center"><Icon Glyph="E9D9" Size="18" HorizontalAlignment="Center" VerticalAlignment="Center"/></Border><StackPanel Grid.Column="1" VerticalAlignment="Center"><TextBlock Text="{Binding PingNowText}" FontSize="22" FontWeight="SemiBold"/><TextBlock Text="Задержка" Style="{StaticResource Muted}" FontSize="12"/></StackPanel></Grid></Border>
            <Border x:Name="CardUp" Grid.Column="2" Style="{StaticResource Card}" Padding="14,12"><Grid ColumnSpacing="14"><Grid.ColumnDefinitions><ColumnDefinition Width="40"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions><Border Width="40" Height="40" CornerRadius="10" Background="#22808080" VerticalAlignment="Center"><Icon Glyph="E916" Size="18" HorizontalAlignment="Center" VerticalAlignment="Center"/></Border><StackPanel Grid.Column="1" VerticalAlignment="Center"><TextBlock Text="{Binding Uptime}" FontSize="22" FontWeight="SemiBold"/><TextBlock Text="Время в сети" Style="{StaticResource Muted}" FontSize="12"/></StackPanel></Grid></Border>
            <Border x:Name="CardTraf" Grid.Column="4" Style="{StaticResource Card}" Padding="14,12"><Grid ColumnSpacing="14"><Grid.ColumnDefinitions><ColumnDefinition Width="40"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions><Border Width="40" Height="40" CornerRadius="10" Background="#22808080" VerticalAlignment="Center"><Icon Glyph="E8EE" Size="18" HorizontalAlignment="Center" VerticalAlignment="Center"/></Border><StackPanel Grid.Column="1" VerticalAlignment="Center"><TextBlock FontSize="22" FontWeight="SemiBold"><Run Text="{Binding TotalDownText, Mode=OneWay}"/></TextBlock><TextBlock Text="Принято за сеанс" Style="{StaticResource Muted}" FontSize="12"/></StackPanel></Grid></Border>
          </Grid>
        </StackPanel>
      </Grid>
      <Border x:Name="CardTop" Style="{StaticResource Card}" Padding="18,14" Margin="0,16,0,0">
            <StackPanel>
              <TextBlock Text="Избранное и текущий сервер" Style="{StaticResource Section}" Margin="0,0,0,6"/>
              <ItemsControl ItemsSource="{Binding Top}"><ItemsControl.ItemTemplate><DataTemplate>
                <Grid Margin="0,5"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                  <Border Width="30" Height="22" CornerRadius="3" BorderThickness="1" BorderBrush="#33808080" Margin="0,0,12,0" VerticalAlignment="Center"><Image Source="{Brush FlagImage Country}" Stretch="UniformToFill"/></Border>
                  <StackPanel Grid.Column="1"><TextBlock Text="{Binding Name}"/><TextBlock Text="{Binding Proto}" Style="{StaticResource Muted}"/></StackPanel>
                  <TextBlock Grid.Column="2" Text="{Binding PingText}" FontWeight="SemiBold" Foreground="{Brush PingBrush PingKind}" VerticalAlignment="Center"/>
                </Grid></DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
            </StackPanel>
          </Border>
    </StackPanel>
  </ScrollViewer>
</UserControl>
