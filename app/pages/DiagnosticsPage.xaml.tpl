<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ScrollViewer VerticalScrollBarVisibility="Auto">
    <StackPanel Margin="36,16,36,24">
      <PageHeader Title="Диагностика" Sub="Проверка всего пути: от ядер приложения до трафика"><Button Style="{StaticResource PrimaryButton}" Command="{Binding RunDiagCmd}" IsEnabled="{Binding NotDiagBusy}" Padding="16,6"><StackPanel Orientation="Horizontal"><Icon Glyph="E895" Size="13" Margin="0,0,8,0" VerticalAlignment="Center"/><TextBlock Text="Запустить проверку"/></StackPanel></Button></PageHeader>
      <Border x:Name="CardState" Style="{StaticResource Card}" Padding="24" Margin="0,0,0,16">
        <Grid ColumnSpacing="22">
          <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
          <Border Width="68" Height="68" CornerRadius="34" Background="#22808080" VerticalAlignment="Top"><FontIcon x:Name="StateIcon" Glyph="{Binding DiagGlyph}" FontSize="30" Foreground="{Brush DiagBrush DiagState}" HorizontalAlignment="Center" VerticalAlignment="Center" RenderTransformOrigin="0.5,0.5"/></Border>
          <StackPanel Grid.Column="1" VerticalAlignment="Center">
            <TextBlock Text="{Binding DiagTitle}" FontSize="22" FontWeight="SemiBold"/>
            <TextBlock Text="{Binding DiagSummary}" Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="0,4,0,0"/>
            <Grid Visibility="{Vis DiagRunning}" Margin="0,14,0,0" ColumnSpacing="12"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
              <ProgressBar Minimum="0" Maximum="100" Value="{Binding DiagProgress}" VerticalAlignment="Center"/>
              <TextBlock Grid.Column="1" Text="{Binding DiagProgressText}" Style="{StaticResource Mono}" VerticalAlignment="Center"/>
            </Grid>
          </StackPanel>
        </Grid>
      </Border>
      <ItemsControl ItemsSource="{Binding DiagSteps}">
        <ItemsControl.ItemTemplate><DataTemplate>
          <Border Style="{StaticResource RowCard}">
            <Grid ColumnSpacing="14"><Grid.ColumnDefinitions><ColumnDefinition Width="28"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
              <TextBlock FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" Text="{Binding Glyph}" Foreground="{Brush DiagBrush Status}" FontSize="18" VerticalAlignment="Center"/>
              <StackPanel Grid.Column="1"><TextBlock Text="{Binding Name}" FontWeight="SemiBold"/><TextBlock Text="{Binding Detail}" Style="{StaticResource Muted}" TextWrapping="Wrap"/></StackPanel>
            </Grid>
          </Border>
        </DataTemplate></ItemsControl.ItemTemplate>
      </ItemsControl>
      <TextBlock Text="Проверить соединение" Style="{StaticResource Section}" Margin="2,22,0,8"/>
      <TextBlock Text="Показывает, где обрывается путь до сервера: имя, соединение, рукопожатие и настоящий клиент (тот же naive, что в подключении, с выдуманным паролем: ваши пароли и ключи в журнал не попадают). 12 попыток, один журнал, он же попадает в архив диагностики." Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="2,0,0,10"/>
      <Row Icon="E8FD" Title="Все сохранённые серверы" Desc="По очереди, с паузами 10–20 с. Без отметки проверяется один выбранный сервер"><Toggle Bind="PathTestAll"/></Row>
      <Row Icon="E8D4" Title="Показать имена серверов в журнале" Desc="Без отметки серверы в журнале скрыты за метками"><Toggle Bind="PathTestNames"/></Row>
      <Button Style="{StaticResource PrimaryButton}" Command="{Binding PathTestCmd}" HorizontalAlignment="Left" Padding="18,7" Margin="0,8,0,0"><StackPanel Orientation="Horizontal"><Icon Glyph="E9D9" Size="13" Margin="0,0,8,0" VerticalAlignment="Center"/><TextBlock Text="{Binding PathTestButtonText}"/></StackPanel></Button>
    </StackPanel>
  </ScrollViewer>
</UserControl>
