<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:ctl="using:Kvn.Ui.Controls">
  <ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel Margin="36,12,36,28">
    <PageHeader Title="Обновления" Sub="Подписанные выпуски: каждый файл сверяется со списком, подписанным ключом проекта">
      <Button Style="{StaticResource PrimaryButton}" Command="{Binding Updates.CheckCmd}" IsEnabled="{Binding Updates.Idle}" Padding="18,6"><StackPanel Orientation="Horizontal"><Icon Glyph="E895" Size="13" Margin="0,0,8,0" VerticalAlignment="Center"/><TextBlock Text="Проверить"/></StackPanel></Button>
    </PageHeader>
    <Border x:Name="CardHero" Style="{StaticResource Card}" Padding="24" Margin="0,0,0,14">
      <Grid ColumnSpacing="22">
        <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
        <Border Width="68" Height="68" CornerRadius="34" Background="#22808080" VerticalAlignment="Top"><FontIcon x:Name="StateIcon" Glyph="{Binding Updates.StateGlyph}" FontSize="30" Foreground="{Brush DiagBrush Updates.StateColor}" HorizontalAlignment="Center" VerticalAlignment="Center" RenderTransformOrigin="0.5,0.5"/></Border>
        <StackPanel Grid.Column="1" VerticalAlignment="Center">
          <TextBlock Text="{Binding Updates.Status}" FontSize="22" FontWeight="SemiBold" TextWrapping="Wrap"/>
          <TextBlock x:Name="FunnyText" Text="{Binding Updates.FunnyLine}" FontSize="15" FontStyle="Italic" Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="0,6,0,2" MinHeight="22"/>
          <StackPanel Orientation="Horizontal" Margin="0,4,0,0" Spacing="8"><TextBlock Text="Установлена версия" Style="{StaticResource Muted}"/><TextBlock Text="{Binding Updates.CurrentVersion}" FontWeight="SemiBold"/><Border Style="{StaticResource Pill}"><TextBlock Text="Dev" Style="{StaticResource Muted}"/></Border></StackPanel>
          <TextBlock Text="{Binding Updates.PlanLine}" Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="0,6,0,0"/>
          <StackPanel Visibility="{Vis Updates.Busy}" Margin="0,18,0,0" Spacing="10">
            <Grid>
              <TextBlock Text="{Binding Updates.ProgressText}" FontSize="30" FontWeight="SemiBold" VerticalAlignment="Bottom"/>
              <TextBlock Text="{Binding Updates.ProgressDetail}" Style="{StaticResource Muted}" HorizontalAlignment="Right" VerticalAlignment="Bottom" Margin="0,0,2,4"/>
            </Grid>
            <Border x:Name="BarTrack" Height="20" CornerRadius="10" Background="#26808080" BorderBrush="#18808080" BorderThickness="1">
              <Grid x:Name="BarHost" HorizontalAlignment="Left" Width="0">
                <Border x:Name="BarFill" CornerRadius="9" HorizontalAlignment="Stretch">
                  <Border.Background><LinearGradientBrush StartPoint="0,0" EndPoint="1,0"><GradientStop Color="{ThemeResource SystemAccentColorDark1}" Offset="0"/><GradientStop Color="{ThemeResource SystemAccentColor}" Offset="0.55"/><GradientStop Color="{ThemeResource SystemAccentColorLight2}" Offset="1"/></LinearGradientBrush></Border.Background>
                </Border>
                <Rectangle x:Name="BarShine" Width="90" HorizontalAlignment="Left" RadiusX="9" RadiusY="9">
                  <Rectangle.Fill><LinearGradientBrush StartPoint="0,0" EndPoint="1,0"><GradientStop Color="#00FFFFFF" Offset="0"/><GradientStop Color="#55FFFFFF" Offset="0.5"/><GradientStop Color="#00FFFFFF" Offset="1"/></LinearGradientBrush></Rectangle.Fill>
                </Rectangle>
              </Grid>
            </Border>
          </StackPanel>
        </StackPanel>
        <Button Grid.Column="2" Style="{StaticResource PrimaryButton}" Command="{Binding Updates.RestartNowCmd}" Visibility="{Vis Updates.Staged}" VerticalAlignment="Center" Padding="20,8"><TextBlock Text="Перезапустить и обновить"/></Button>
        <Button Grid.Column="2" Style="{StaticResource PrimaryButton}" Command="{Binding Updates.InstallCmd}" IsEnabled="{Binding Updates.Idle}" Visibility="{Vis Updates.ShowInstall}" VerticalAlignment="Center" Padding="20,8"><StackPanel Orientation="Horizontal"><Icon Glyph="E896" Size="14" Margin="0,0,8,0" VerticalAlignment="Center"/><TextBlock Text="Скачать и установить"/></StackPanel></Button>
      </Grid>
    </Border>
    <Border Style="{StaticResource Card}" Padding="24,18" Margin="0,0,0,14" Visibility="{Vis Updates.HasNotes}">
      <StackPanel>
        <StackPanel Orientation="Horizontal" Spacing="10" Margin="0,0,0,4"><Icon Glyph="E946" Size="16" VerticalAlignment="Center"/><TextBlock Text="О выпуске" FontSize="16" FontWeight="SemiBold"/></StackPanel>
        <ctl:MarkdownView x:Name="NotesView" Markdown="{Binding Updates.Notes}" Margin="0,8,0,0"/>
      </StackPanel>
    </Border>
    <TextBlock Text="Как работает обновление" FontSize="16" FontWeight="SemiBold" Margin="2,10,0,8"/>
    <Border Style="{StaticResource RowCard}"><Grid ColumnSpacing="14"><Grid.ColumnDefinitions><ColumnDefinition Width="30"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions><Icon Glyph="E72E" Size="18" VerticalAlignment="Center"/><StackPanel Grid.Column="1"><TextBlock Text="Только подписанные выпуски" FontWeight="SemiBold"/><TextBlock Text="Список файлов выпуска подписан ключом проекта: подменённый файл не пройдёт проверку, даже если сервер отдаёт его без ошибок." Style="{StaticResource Muted}" TextWrapping="Wrap"/></StackPanel></Grid></Border>
    <Border Style="{StaticResource RowCard}"><Grid ColumnSpacing="14"><Grid.ColumnDefinitions><ColumnDefinition Width="30"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions><Icon Glyph="E8EF" Size="18" VerticalAlignment="Center"/><StackPanel Grid.Column="1"><TextBlock Text="Скачивается только изменившееся" FontWeight="SemiBold"/><TextBlock Text="Приложение сверяет файлы на диске со списком выпуска и берёт недостающие: у соседних компьютеров с той же версией или с сервера выпусков." Style="{StaticResource Muted}" TextWrapping="Wrap"/></StackPanel></Grid></Border>
    <Border Style="{StaticResource RowCard}"><Grid ColumnSpacing="14"><Grid.ColumnDefinitions><ColumnDefinition Width="30"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions><Icon Glyph="E7A7" Size="18" VerticalAlignment="Center"/><StackPanel Grid.Column="1"><TextBlock Text="Если новая версия не запустилась, вернётся прежняя" FontWeight="SemiBold"/><TextBlock Text="Прежняя версия хранится, пока новая не подтвердит запуск. Серверы, подписки и настройки при обновлении сохраняются." Style="{StaticResource Muted}" TextWrapping="Wrap"/></StackPanel></Grid></Border>
    <Border Style="{StaticResource RowCard}"><Grid ColumnSpacing="14"><Grid.ColumnDefinitions><ColumnDefinition Width="30"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions><Icon Glyph="E7B8" Size="18" VerticalAlignment="Center"/><StackPanel Grid.Column="1"><TextBlock Text="Dev-сборки идут отдельной линией" FontWeight="SemiBold"/><TextBlock Text="Пробные выпуски не смешиваются со стабильными: стабильные версии их не видят, а они не видят стабильных." Style="{StaticResource Muted}" TextWrapping="Wrap"/></StackPanel></Grid></Border>
  </StackPanel></ScrollViewer>
</UserControl>
