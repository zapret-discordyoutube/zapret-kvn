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
          <TextBlock Text="{Binding Updates.Face}" FontSize="18" Style="{StaticResource Muted}" Margin="0,4,0,0"/>
          <StackPanel Orientation="Horizontal" Margin="0,4,0,0" Spacing="8"><TextBlock Text="Установлена версия" Style="{StaticResource Muted}"/><TextBlock Text="{Binding Updates.CurrentVersion}" FontWeight="SemiBold"/><Border Style="{StaticResource Pill}"><TextBlock Text="Dev" Style="{StaticResource Muted}"/></Border></StackPanel>
          <TextBlock Text="{Binding Updates.PlanLine}" Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="0,6,0,0"/>
          <Grid Visibility="{Vis Updates.Busy}" Margin="0,14,0,0" ColumnSpacing="12"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
            <ProgressBar Minimum="0" Maximum="1" Value="{Binding Updates.Progress}" VerticalAlignment="Center"/>
            <TextBlock Grid.Column="1" Text="{Binding Updates.ProgressText}" Style="{StaticResource Mono}" VerticalAlignment="Center"/>
          </Grid>
        </StackPanel>
        <Button Grid.Column="2" Style="{StaticResource PrimaryButton}" Command="{Binding Updates.RestartNowCmd}" Visibility="{Vis Updates.Staged}" VerticalAlignment="Center" Padding="20,8"><TextBlock Text="Перезапустить и обновить"/></Button>
        <Button Grid.Column="2" Style="{StaticResource PrimaryButton}" Command="{Binding Updates.InstallCmd}" IsEnabled="{Binding Updates.Idle}" Visibility="{Vis Updates.HasOffer}" VerticalAlignment="Center" Padding="20,8"><StackPanel Orientation="Horizontal"><Icon Glyph="E896" Size="14" Margin="0,0,8,0" VerticalAlignment="Center"/><TextBlock Text="Скачать и установить"/></StackPanel></Button>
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
