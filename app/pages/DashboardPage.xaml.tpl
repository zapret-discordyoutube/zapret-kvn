<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:ctl="using:Kvn.Ui.Controls">
  <ScrollViewer VerticalScrollBarVisibility="Auto">
    <StackPanel Margin="36,16,36,24">
      <PageHeader Title="Панель" Sub="Состояние подключения и трафик в реальном времени"/>
      <Border x:Name="CardScene" Style="{StaticResource Card}" Padding="0" Margin="0,0,0,16"><ctl:ConnectionScene x:Name="Scene"/></Border>
      <Grid>
        <Grid.ColumnDefinitions><ColumnDefinition Width="380"/><ColumnDefinition Width="16"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
        <Border x:Name="CardOrb" Style="{StaticResource Card}" Padding="24">
          <StackPanel>
            <TextBlock Text="Статус" Style="{StaticResource Muted}"/>
            <TextBlock Text="{Binding StateText}" FontSize="30" FontWeight="SemiBold" Margin="0,2,0,0"/>
            <TextBlock Text="{Binding StateHint}" Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="0,6,0,22"/>
            <Button Command="{Binding GoCmd}" CommandParameter="servers" HorizontalAlignment="Stretch" Padding="0,10"><StackPanel Orientation="Horizontal"><Icon Glyph="E774" Size="15" Margin="0,0,10,0" VerticalAlignment="Center"/><TextBlock Text="Сменить сервер" VerticalAlignment="Center"/></StackPanel></Button>
            <Border Style="{StaticResource Pill}" HorizontalAlignment="Left" Margin="0,30,0,0"><StackPanel Orientation="Horizontal"><Icon Glyph="E774" Size="12" Margin="0,0,8,0" VerticalAlignment="Center"/><TextBlock Text="{Binding CurrentName}" Style="{StaticResource Muted}"/></StackPanel></Border>
            <Expander x:Name="DiagExpander" Header="Диагностика соединения" Margin="0,18,0,0" HorizontalAlignment="Stretch" HorizontalContentAlignment="Stretch">
              <StackPanel>
                <Button Content="Запустить проверку" Command="{Binding RunDiagCmd}" IsEnabled="{Binding NotDiagBusy}" Margin="0,0,0,10"/>
                <ItemsControl ItemsSource="{Binding DiagSteps}"><ItemsControl.ItemTemplate><DataTemplate>
                  <Grid Margin="0,4"><Grid.ColumnDefinitions><ColumnDefinition Width="28"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                    <TextBlock FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" Text="{Binding Glyph}" Foreground="{Brush DiagBrush Status}" FontSize="15" VerticalAlignment="Center"/>
                    <TextBlock Grid.Column="1" Text="{Binding Name}" VerticalAlignment="Center"/>
                    <TextBlock Grid.Column="2" Text="{Binding Detail}" Style="{StaticResource Muted}" VerticalAlignment="Center"/></Grid>
                </DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
                <TextBlock Text="{Binding DiagSummary}" Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="0,8,0,0"/>
              </StackPanel>
            </Expander>
          </StackPanel>
        </Border>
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
            <Border x:Name="CardPing" Style="{StaticResource Card}" Padding="16"><StackPanel><Icon Glyph="E9D9" Size="18"/><TextBlock Text="{Binding PingNowText}" FontSize="24" FontWeight="SemiBold" Margin="0,8,0,0"/><TextBlock Text="Задержка" Style="{StaticResource Muted}"/></StackPanel></Border>
            <Border x:Name="CardUp" Grid.Column="2" Style="{StaticResource Card}" Padding="16"><StackPanel><Icon Glyph="E916" Size="18"/><TextBlock Text="{Binding Uptime}" FontSize="24" FontWeight="SemiBold" Margin="0,8,0,0"/><TextBlock Text="Время в сети" Style="{StaticResource Muted}"/></StackPanel></Border>
            <Border x:Name="CardTraf" Grid.Column="4" Style="{StaticResource Card}" Padding="16"><StackPanel><Icon Glyph="E8EE" Size="18"/><TextBlock FontSize="24" FontWeight="SemiBold" Margin="0,8,0,0"><Run Text="{Binding TotalDownText, Mode=OneWay}"/></TextBlock><TextBlock Text="Принято за сеанс" Style="{StaticResource Muted}"/></StackPanel></Border>
          </Grid>
        </StackPanel>
      </Grid>
      <Grid Margin="0,16,0,0">
        <Grid.ColumnDefinitions><ColumnDefinition Width="380"/><ColumnDefinition Width="16"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
        <Border x:Name="CardQuick" Style="{StaticResource Card}" Padding="18,14">
          <StackPanel>
            <TextBlock Text="Быстрые настройки" Style="{StaticResource Section}" Margin="0,0,0,6"/>
            <Grid Margin="0,6"><TextBlock Text="Режим TUN" VerticalAlignment="Center"/><Toggle Bind="Cfg.Tun" HorizontalAlignment="Right"/></Grid>
            <Grid Margin="0,6"><TextBlock Text="Системный прокси" VerticalAlignment="Center"/><Toggle Bind="Cfg.SysProxy" HorizontalAlignment="Right"/></Grid>
            <Grid Margin="0,6"><TextBlock Text="Аварийный выключатель" VerticalAlignment="Center"/><Toggle Bind="Cfg.KillSwitch" HorizontalAlignment="Right"/></Grid>
            <Grid Margin="0,6"><TextBlock Text="Блокировать QUIC" VerticalAlignment="Center"/><Toggle Bind="Cfg.BlockQuic" HorizontalAlignment="Right"/></Grid>
            <Grid Margin="0,6"><TextBlock Text="Россия напрямую" VerticalAlignment="Center"/><Toggle Bind="Cfg.BypassRu" HorizontalAlignment="Right"/></Grid>
            <Grid Margin="0,6"><TextBlock Text="WARP как входной хоп" VerticalAlignment="Center"/><Toggle Bind="Cfg.WarpHop" HorizontalAlignment="Right"/></Grid>
          </StackPanel>
        </Border>
        <StackPanel Grid.Column="2">
          <Border x:Name="CardTop" Style="{StaticResource Card}" Padding="18,14">
            <StackPanel>
              <TextBlock Text="Самые быстрые серверы" Style="{StaticResource Section}" Margin="0,0,0,6"/>
              <ItemsControl ItemsSource="{Binding Top}"><ItemsControl.ItemTemplate><DataTemplate>
                <Grid Margin="0,5"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                  <Border Width="30" Height="22" CornerRadius="3" BorderThickness="1" BorderBrush="#33808080" Margin="0,0,12,0" VerticalAlignment="Center"><Image Source="{Brush FlagImage Country}" Stretch="UniformToFill"/></Border>
                  <StackPanel Grid.Column="1"><TextBlock Text="{Binding Name}"/><TextBlock Text="{Binding Proto}" Style="{StaticResource Muted}"/></StackPanel>
                  <TextBlock Grid.Column="2" Text="{Binding PingText}" FontWeight="SemiBold" Foreground="{Brush PingBrush PingKind}" VerticalAlignment="Center"/>
                </Grid></DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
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
      </Grid>
    </StackPanel>
  </ScrollViewer>
</UserControl>
