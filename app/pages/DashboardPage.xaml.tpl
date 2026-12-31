<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:ctl="using:Kvn.Ui.Controls">
  <ScrollViewer VerticalScrollBarVisibility="Auto">
    <StackPanel Margin="36,16,36,24">
      <PageHeader Title="Панель" Sub="Состояние подключения и трафик в реальном времени"/>
      <Border x:Name="CardScene" Style="{StaticResource Card}" Padding="0" Margin="0,0,0,16">
        <StackPanel>
          <ctl:ConnectionScene x:Name="Scene"/>
          <Grid Margin="36,0,36,22" ColumnSpacing="16">
            <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
            <StackPanel HorizontalAlignment="Left" Spacing="2"><TextBlock Text="Режим" Style="{StaticResource Muted}"/><TextBlock Text="{Binding ModeText}" FontSize="16" FontWeight="SemiBold"/><TextBlock Text="{Binding ModeHint}" Style="{StaticResource Muted}" FontSize="12" TextWrapping="Wrap" MaxWidth="300"/></StackPanel>
            <StackPanel Grid.Column="1" HorizontalAlignment="Center" Spacing="2"><TextBlock Text="{Binding StateText}" Style="{StaticResource Muted}" HorizontalAlignment="Center"/><TextBlock Text="{Binding Uptime}" FontSize="34" FontWeight="SemiBold" HorizontalAlignment="Center" Visibility="{Vis IsOn}"/></StackPanel>
            <StackPanel Grid.Column="2" HorizontalAlignment="Right" Spacing="2"><TextBlock Text="Сервер" Style="{StaticResource Muted}" HorizontalAlignment="Right"/><TextBlock Text="{Binding ServerLine}" FontSize="16" FontWeight="SemiBold" HorizontalAlignment="Right" TextTrimming="CharacterEllipsis"/><TextBlock Text="{Binding ServerPingText}" Visibility="{Vis HasServerPing}" Style="{StaticResource Muted}" FontSize="12" HorizontalAlignment="Right"/><Button Command="{Binding CopyInstallCodeCmd}" HorizontalAlignment="Right" Margin="0,6,0,0" Padding="6,2" Background="Transparent" BorderThickness="0" ToolTipService.ToolTip="Код установки: пришлите его поддержке или снимок экрана, по нему найдутся отчёты и журналы этой программы. Нажмите, чтобы скопировать"><StackPanel Orientation="Horizontal" Spacing="6"><TextBlock Text="{Binding InstallCode}" Style="{StaticResource Mono}" FontSize="11" Opacity="0.6"/><Icon Glyph="E8C8" Size="10" Opacity="0.5"/></StackPanel></Button></StackPanel>
          </Grid>
          <Grid Margin="36,0,36,22" Visibility="{Vis HasEnded}" ColumnSpacing="16">
            <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
            <StackPanel VerticalAlignment="Center" Spacing="2"><TextBlock Text="{Binding EndedTitle}" FontSize="20" FontWeight="SemiBold" TextWrapping="Wrap"/><TextBlock Text="{Binding EndedHint}" Style="{StaticResource Muted}" TextWrapping="Wrap"/></StackPanel>
            <StackPanel Grid.Column="1" Orientation="Horizontal" Spacing="8" VerticalAlignment="Center"><Button Content="Продлить" Command="{Binding RenewCmd}" Style="{StaticResource PrimaryButton}" Padding="24,8"/><Button Content="{Binding CheckRenewedText}" Command="{Binding CheckRenewedCmd}" IsEnabled="{Binding CanCheckRenewed}" Padding="18,8"/></StackPanel>
          </Grid>
          <Grid Margin="36,0,36,22" Visibility="{Vis ApplyWaits}" ColumnSpacing="16">
            <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
            <TextBlock Text="{Binding ApplyWaitingText}" TextWrapping="Wrap" VerticalAlignment="Center"/>
            <Button Grid.Column="1" Content="{Binding ApplyNowText}" Command="{Binding ApplyNowCmd}" Padding="18,8" VerticalAlignment="Center"/>
          </Grid>
          <Grid Margin="36,0,36,22" Visibility="{Vis HasFull}" ColumnSpacing="16">
            <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
            <TextBlock Text="{Binding FullText}" TextWrapping="Wrap" VerticalAlignment="Center"/>
            <StackPanel Grid.Column="1" Orientation="Horizontal" Spacing="8" VerticalAlignment="Center"><Button Content="Остаться" Command="{Binding FullStayCmd}" Padding="18,8"/><Button Content="Перейти" Command="{Binding FullLeaveCmd}" Style="{StaticResource PrimaryButton}" Padding="24,8"/></StackPanel>
          </Grid>
          <Grid Margin="36,0,36,22" Visibility="{Vis HasDrops}" ColumnSpacing="16">
            <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
            <TextBlock Text="{Binding DropsText}" TextWrapping="Wrap" VerticalAlignment="Center"/>
            <StackPanel Grid.Column="1" Orientation="Horizontal" Spacing="8" VerticalAlignment="Center"><Button Content="Остаться" Command="{Binding DropsStayCmd}" Padding="18,8"/><Button Content="Перейти" Command="{Binding DropsLeaveCmd}" Style="{StaticResource PrimaryButton}" Padding="24,8"/></StackPanel>
          </Grid>
          <StackPanel Margin="36,0,36,22" Visibility="{Vis HasFamilyAdvice}" Spacing="8">
            <TextBlock Text="{Binding FamilyAdviceText}" TextWrapping="Wrap"/>
            <Button Content="{Binding EnableIpv6ButtonText}" Command="{Binding EnableIpv6FirstCmd}" Visibility="{Vis ShowEnableIpv6Button}" Style="{StaticResource PrimaryButton}" HorizontalAlignment="Left" Padding="18,7"/>
          </StackPanel>
          <StackPanel Margin="36,0,36,22" Visibility="{Vis HasDiagnosis}" Spacing="8">
            <TextBlock Text="{Binding DiagnosisText}" TextWrapping="Wrap"/>
            <Button Content="{Binding ReportButtonText}" Command="{Binding SendReportCmd}" IsEnabled="{Binding CanSendReport}" Visibility="{Vis ShowReportButton}" HorizontalAlignment="Left" Padding="18,7" Background="#22808080"/>
            <Button Content="{Binding PathTestButtonText}" Command="{Binding PathTestCmd}" HorizontalAlignment="Left" Padding="18,7" Background="#22808080" ToolTipService.ToolTip="Покажет, где обрывается путь до сервера. Проверяется выбранный сервер, один журнал можно отправить целиком"/>
            <TextBlock Text="{Binding ReportNote}" Visibility="{Vis HasReportNote}" Style="{StaticResource Muted}" TextWrapping="Wrap"/>
            <TextBlock Text="{Binding InstallCodeLine}" Style="{StaticResource Muted}" FontSize="12" IsTextSelectionEnabled="True" ToolTipService.ToolTip="Пришлите этот код поддержке или снимок экрана: по нему находятся отчёты этой программы. Если подписка из бота Zapret VPN, поддержка видит их и на карточке вашего аккаунта."/>
          </StackPanel>
          <StackPanel Margin="36,0,36,22" Visibility="{Vis HasRecentLines}" Spacing="6">
            <TextBlock Text="Последние попытки" Style="{StaticResource Muted}"/>
            <ItemsControl ItemsSource="{Binding RecentLines}"><ItemsControl.ItemTemplate><DataTemplate>
              <Grid ColumnSpacing="14" Padding="0,3"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="3*"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="5*"/></Grid.ColumnDefinitions>
                <TextBlock Text="{Binding When}" Style="{StaticResource Mono}" VerticalAlignment="Center"/>
                <StackPanel Grid.Column="1" Orientation="Horizontal" Spacing="8" VerticalAlignment="Center"><Border Width="22" Height="15" CornerRadius="3" BorderThickness="1" BorderBrush="#33808080" Visibility="{Vis HasFlag}" VerticalAlignment="Center"><Image Source="{Brush FlagImage Country}" Stretch="UniformToFill"/></Border><TextBlock Text="{Binding Name}" FontWeight="SemiBold" TextTrimming="CharacterEllipsis" VerticalAlignment="Center"/></StackPanel>
                <Border Grid.Column="2" Style="{StaticResource Pill}" VerticalAlignment="Center"><TextBlock Text="{Binding Side}"/></Border>
                <TextBlock Grid.Column="3" Text="{Binding Text}" TextWrapping="Wrap" Style="{StaticResource Muted}" VerticalAlignment="Center"/>
              </Grid>
            </DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
          </StackPanel>
        </StackPanel>
      </Border>
      <Grid>
        <Grid.ColumnDefinitions><ColumnDefinition Width="380"/><ColumnDefinition Width="16"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
        <StackPanel>
        <Border x:Name="CardQuick" Style="{StaticResource Card}" Padding="18,16">
          <StackPanel Spacing="12">
            <TextBlock Text="Режим работы" Style="{StaticResource Section}"/>
            <Grid ColumnSpacing="10">
              <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
              <Button Command="{Binding SetProxyModeCmd}" HorizontalAlignment="Stretch" VerticalAlignment="Stretch" HorizontalContentAlignment="Left" Padding="14,12" CornerRadius="10" Background="{Brush ModeTileBrush Cfg.ProxyTileState}">
                <Grid><StackPanel Spacing="4"><StackPanel Orientation="Horizontal" Spacing="8"><Icon Glyph="E839" Size="16"/><TextBlock Text="Прокси" FontWeight="SemiBold"/></StackPanel><TextBlock Text="Через туннель идут программы, которые используют прокси Windows" FontSize="11" TextWrapping="Wrap" Opacity="0.75"/></StackPanel><FontIcon Glyph="&#xE73E;" FontSize="14" HorizontalAlignment="Right" VerticalAlignment="Top" Margin="0,0,-6,0" Visibility="{Vis Cfg.IsProxyMode}"/></Grid>
              </Button>
              <Button Grid.Column="1" Command="{Binding SetTunModeCmd}" HorizontalAlignment="Stretch" VerticalAlignment="Stretch" HorizontalContentAlignment="Left" Padding="14,12" CornerRadius="10" Background="{Brush ModeTileBrush Cfg.TunTileState}">
                <Grid><StackPanel Spacing="4"><StackPanel Orientation="Horizontal" Spacing="8"><Icon Glyph="E968" Size="16"/><TextBlock Text="TUN" FontWeight="SemiBold"/></StackPanel><TextBlock Text="Весь трафик компьютера идёт через туннель" FontSize="11" TextWrapping="Wrap" Opacity="0.75"/></StackPanel><FontIcon Glyph="&#xE73E;" FontSize="14" HorizontalAlignment="Right" VerticalAlignment="Top" Visibility="{Vis Cfg.Tun}"/></Grid>
              </Button>
            </Grid>
            <Grid Visibility="{Vis Cfg.IsProxyMode}" ColumnSpacing="12"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
              <StackPanel><TextBlock Text="Системный прокси Windows"/><TextBlock Text="{Binding SystemProxyHint}" Style="{StaticResource Muted}" FontSize="11" TextWrapping="Wrap"/></StackPanel>
              <Toggle Grid.Column="1" Bind="Cfg.SystemProxy" VerticalAlignment="Center"/>
            </Grid>
            <Grid Visibility="{Vis Cfg.ProxyEnvActive}" ColumnSpacing="12"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
              <StackPanel><TextBlock Text="Переменные прокси для программ"/><TextBlock Text="HTTPS_PROXY и другие: через туннель идут и программы, которые не смотрят на прокси Windows (Codex, Claude Code, Gemini CLI). Запущенные раньше программы нужно перезапустить" Style="{StaticResource Muted}" FontSize="11" TextWrapping="Wrap"/></StackPanel>
              <Toggle Grid.Column="1" Bind="Cfg.ProxyEnv" VerticalAlignment="Center"/>
            </Grid>
            <TextBlock Text="TUN или прокси — со следующего подключения, системный прокси Windows включается и выключается сразу." Style="{StaticResource Muted}" FontSize="11" TextWrapping="Wrap"/>
            <TextBlock Text="Локальный прокси" Style="{StaticResource Section}" Margin="0,6,0,0"/>
            <Grid ColumnSpacing="10" RowSpacing="6"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
              <TextBlock Text="SOCKS5" Style="{StaticResource Muted}" VerticalAlignment="Center" MinWidth="52"/><TextBlock Grid.Column="1" Text="{Binding ProxySocksText}" Style="{StaticResource Mono}" VerticalAlignment="Center"/><Button Grid.Column="2" Command="{Binding CopySocksCmd}" Style="{StaticResource GhostButton}" Padding="0" MinWidth="30" MinHeight="30" ToolTipService.ToolTip="Копировать"><Icon Glyph="E8C8" Size="13"/></Button>
              <TextBlock Grid.Row="1" Text="HTTP" Style="{StaticResource Muted}" VerticalAlignment="Center"/><TextBlock Grid.Row="1" Grid.Column="1" Text="{Binding ProxyHttpText}" Style="{StaticResource Mono}" VerticalAlignment="Center"/><Button Grid.Row="1" Grid.Column="2" Command="{Binding CopyHttpCmd}" Style="{StaticResource GhostButton}" Padding="0" MinWidth="30" MinHeight="30" ToolTipService.ToolTip="Копировать"><Icon Glyph="E8C8" Size="13"/></Button>
            </Grid>
            <TextBlock Text="{Binding ProxyNote}" Style="{StaticResource Muted}" FontSize="12" TextWrapping="Wrap"/>
            <Button Command="{Binding GoCmd}" CommandParameter="devices" HorizontalAlignment="Stretch" Padding="12,8" CornerRadius="8" AutomationProperties.Name="Подключить телефон или телевизор"><StackPanel Orientation="Horizontal" Spacing="10"><Icon Glyph="E88A" Size="14"/><TextBlock Text="Подключить телефон или телевизор"/></StackPanel></Button>
          </StackPanel>
        </Border>
          <Border x:Name="CardLog" Style="{StaticResource Card}" Padding="18,14" Margin="0,16,0,0">
            <StackPanel>
              <TextBlock Text="Последние события" Style="{StaticResource Section}" Margin="0,0,0,6"/>
              <TextBlock Text="Здесь появятся подключения, отключения и сообщения программы" Style="{StaticResource Muted}" FontSize="12" Visibility="{Vis NoRecent}"/>
              <ItemsControl ItemsSource="{Binding Recent}"><ItemsControl.ItemTemplate><DataTemplate>
                <Grid ColumnSpacing="10" Margin="0,4"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions><Ellipse Width="7" Height="7" Fill="{Brush LevelBrush Level}" VerticalAlignment="Center"/><TextBlock Grid.Column="1" Text="{Binding Time}" Style="{StaticResource Muted}" FontSize="12" VerticalAlignment="Center"/><TextBlock Grid.Column="2" Text="{Binding Text}" FontSize="13" TextTrimming="CharacterEllipsis" VerticalAlignment="Center"/></Grid>
              </DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
            </StackPanel>
          </Border>
        </StackPanel>
        <StackPanel Grid.Column="2">
          <Border x:Name="CardSpeed" Style="{StaticResource Card}" ToolTipService.ToolTip="Нажмите, чтобы открыть график на весь экран">
            <StackPanel>
              <Grid>
                <StackPanel Orientation="Horizontal">
                  <StackPanel Margin="0,0,34,0"><TextBlock Text="{Binding DownTitle}" Style="{StaticResource Muted}"/><TextBlock Text="{Binding DownText}" FontSize="34" FontWeight="SemiBold"/><TextBlock Text="{Binding PeakDownLine}" Style="{StaticResource Muted}"/></StackPanel>
                  <StackPanel><TextBlock Text="{Binding UpTitle}" Style="{StaticResource Muted}"/><TextBlock Text="{Binding UpText}" FontSize="34" FontWeight="SemiBold" Foreground="#2EC27E"/><TextBlock Text="{Binding PeakUpLine}" Style="{StaticResource Muted}"/></StackPanel>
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
          <Border x:Name="CardApps" Style="{StaticResource Card}" Padding="18,14" Margin="0,16,0,0">
            <StackPanel>
              <Grid Margin="0,0,0,6"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                <StackPanel Orientation="Horizontal" Spacing="10"><TextBlock Text="Программы сейчас" Style="{StaticResource Section}"/><TextBlock Text="{Binding Programs.SummaryText}" Style="{StaticResource Muted}" FontSize="12" VerticalAlignment="Center"/></StackPanel>
                <Button Grid.Column="1" Command="{Binding GoCmd}" CommandParameter="programs" Padding="12,5" CornerRadius="8"><StackPanel Orientation="Horizontal" Spacing="8"><TextBlock Text="Все программы" FontSize="12"/><Icon Glyph="E76C" Size="11"/></StackPanel></Button>
              </Grid>
              <TextBlock Text="Здесь появятся программы, которые выходят в сеть, когда VPN включён" Style="{StaticResource Muted}" FontSize="12" Visibility="{Vis Programs.NoTop}" Margin="0,6"/>
              <ItemsControl ItemsSource="{Binding Programs.Top}">
                <ItemsControl.ItemTemplate><DataTemplate>
                  <Grid ColumnSpacing="12" Height="44"><Grid.ColumnDefinitions><ColumnDefinition Width="30"/><ColumnDefinition Width="*" MinWidth="120"/><ColumnDefinition Width="120"/><ColumnDefinition Width="100"/><ColumnDefinition Width="86"/></Grid.ColumnDefinitions>
                    <ctl:ProgramIcon Path="{Binding Path}" Letter="{Binding Letter}" Width="28" Height="28" VerticalAlignment="Center"/>
                    <StackPanel Grid.Column="1" VerticalAlignment="Center"><TextBlock Text="{Binding Title}" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/><TextBlock Text="{Binding TopHost}" Style="{StaticResource Muted}" FontSize="11" TextTrimming="CharacterEllipsis"/></StackPanel>
                    <StackPanel Grid.Column="2" Orientation="Horizontal" Spacing="7" VerticalAlignment="Center"><Ellipse Width="8" Height="8" Fill="{Brush PingBrush RouteKind}"/><TextBlock Text="{Binding RouteText}" Style="{StaticResource Muted}" FontSize="12"/></StackPanel>
                    <Grid Grid.Column="3" VerticalAlignment="Center"><Border Height="5" CornerRadius="3" Background="{{R:SubtleFillColorSecondaryBrush}}"/><Border Height="5" CornerRadius="3" Width="{Binding ShareWidth}" MaxWidth="110" HorizontalAlignment="Left" Background="{{R:AccentFillColorDefaultBrush}}"/></Grid>
                    <StackPanel Grid.Column="4" VerticalAlignment="Center" HorizontalAlignment="Right"><TextBlock Text="{Binding SpeedText}" FontWeight="SemiBold" HorizontalAlignment="Right"/><TextBlock Text="{Binding TotalText}" Style="{StaticResource Muted}" FontSize="11" HorizontalAlignment="Right"/></StackPanel>
                  </Grid>
                </DataTemplate></ItemsControl.ItemTemplate>
              </ItemsControl>
            </StackPanel>
          </Border>
        </StackPanel>
      </Grid>
    </StackPanel>
  </ScrollViewer>
</UserControl>
